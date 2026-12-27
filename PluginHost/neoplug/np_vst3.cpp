// neoplug: VST3 hosting on the SDK's hosting helpers (MIT since 3.8).
#include <chrono>
#include <cmath>
#include <memory>
#include <unordered_map>
#include <cstdio>
#include <cstdlib>
#include <atomic>
#include "np_internal.h"
#include "np_vst3_names.h"

#include "public.sdk/source/common/memorystream.h"
#include "public.sdk/source/vst/hosting/eventlist.h"
#include "public.sdk/source/vst/hosting/hostclasses.h"
#include "public.sdk/source/vst/hosting/module.h"
#include "public.sdk/source/vst/hosting/parameterchanges.h"
#include "public.sdk/source/vst/hosting/plugprovider.h"
#include "public.sdk/source/vst/hosting/processdata.h"
#include "public.sdk/source/vst/utility/stringconvert.h"
#include "pluginterfaces/base/funknownimpl.h"
#include "pluginterfaces/gui/iplugview.h"
#include "pluginterfaces/gui/iplugviewcontentscalesupport.h"
#include "pluginterfaces/vst/ivstaudioprocessor.h"
#include "pluginterfaces/vst/ivsteditcontroller.h"
#include "pluginterfaces/vst/ivstevents.h"
#include "pluginterfaces/vst/ivstprocesscontext.h"
#include "pluginterfaces/vst/vstspeaker.h"
#include "pluginterfaces/vst/ivstmidicontrollers.h"
#include "pluginterfaces/vst/ivstnoteexpression.h"
#include "pluginterfaces/vst/ivstunits.h"

#include <algorithm>
#include <mutex>

using namespace Steinberg;
using namespace Steinberg::Vst;

namespace np {

static HostApplication* hostContext()
{
    static std::once_flag once;
    static HostApplication* host = nullptr;
    std::call_once(once, [] {
        host = new HostApplication();
        PluginContextFactory::instance().setPluginContext(host);
    });
    return host;
}

static std::string utf8(const TChar* s) { return StringConvert::convert(s); }

static bool isAudioClass(const VST3::Hosting::ClassInfo& ci) { return ci.category() == kVstAudioEffectClass; }

static void fillInfo(const VST3::Hosting::ClassInfo& ci, const std::string& factoryVendor, np_class_info& out)
{
    out = np_class_info{};
    out.format = NP_FORMAT_VST3;
    copyStr(out.id, sizeof out.id, ci.ID().toString());
    copyStr(out.name, sizeof out.name, ci.name());
    copyStr(out.vendor, sizeof out.vendor, ci.vendor().empty() ? factoryVendor : ci.vendor());
    copyStr(out.version, sizeof out.version, ci.version());
    copyStr(out.category, sizeof out.category, ci.subCategoriesString());
    out.is_instrument = ci.subCategoriesString().find("Instrument") != std::string::npos ? 1 : 0;
}

int vst3List(const std::string& path, std::vector<np_class_info>& out, std::string& err)
{
    hostContext();
    auto module = VST3::Hosting::Module::create(path, err);
    if (!module) return -1;
    auto factory = module->getFactory();
    std::string vendor = factory.info().vendor();
    for (auto& ci : factory.classInfos())
    {
        if (!isAudioClass(ci)) continue;
        np_class_info info;
        fillInfo(ci, vendor, info);
        out.push_back(info);
    }
    return (int)out.size();
}

class Vst3Plugin;

static void dbgParam(const char* src, uint32_t id, double v)
{
    static const bool on = std::getenv("NEOPLUG_DEBUG") != nullptr;
    static std::atomic<int> count{0};
    if (on && count.fetch_add(1) < 1500) std::fprintf(stderr, "[neoplug] vst3 %s: param %u = %.6f\n", src, id, v);
}

class Handler : public U::Implements<U::Directly<IComponentHandler, IUnitHandler>>
{
public:
    explicit Handler(Vst3Plugin* o) : owner(o) {}
    // IUnitHandler: the plug-in's program lists changed (a rename, a load, new pitch names): the note names are read again.
    tresult PLUGIN_API notifyUnitSelection(UnitID) override { return kResultOk; }
    tresult PLUGIN_API notifyProgramListChange(ProgramListID listId, int32 programIndex) override;
    tresult PLUGIN_API beginEdit(ParamID) override { return kResultOk; }
    tresult PLUGIN_API performEdit(ParamID id, ParamValue v) override;
    tresult PLUGIN_API endEdit(ParamID) override { return kResultOk; }
    tresult PLUGIN_API restartComponent(int32 flags) override;
    Vst3Plugin* owner;
};

class Frame : public U::Implements<U::Directly<IPlugFrame>>
{
public:
    explicit Frame(Plugin* o) : owner(o) {}
    // The plugin asks for another size: the host sizes its container and window (the callback), then tells the plugin.
    tresult PLUGIN_API resizeView(IPlugView* view, ViewRect* r) override
    {
        if (!view || !r) return kInvalidArgument;
        if (hostResizing) return kResultOk;   // our own onSize is answering: nothing to ask the host
        ViewRect want = *r;
        if (view->checkSizeConstraint(&want) == kResultOk) *r = want;
        if (owner) owner->guiRequestResize(r->getWidth(), r->getHeight());
        hostResizing = true;
        tresult t = view->onSize(r);
        hostResizing = false;
        return t;
    }
    Plugin* owner;
    bool hostResizing = false;
};

class Vst3Plugin : public Plugin
{
public:
    VST3::Hosting::Module::Ptr module;
    IPtr<PlugProvider> provider;
    IPtr<IComponent> component;
    IPtr<IEditController> controller;
    IPtr<IAudioProcessor> processor;
    IPtr<Handler> handler;
    IPtr<Frame> frame;
    IPtr<IPlugView> view;
    HostProcessData data;
    EventList events{1024}, eventsOut{256};
    ParameterChanges paramsIn{64}, paramsOut{64};
    IPtr<IMidiMapping> midiMapping;
    int32 midiMap[16][130];            // [channel][controller] -> parameter id, -1 = none
    NoteTracker notes;
    int mainIn = -1, auxIn = -1, mainOut = -1;   // bus indices
    int auxChannelsActive = 0;
    ProcessContext context{};
    ParamRing toProcessor, toController;
    ParamRing fromEditor;   // the plug-in's own view reported these through IComponentHandler::performEdit (several threads produce; idle() consumes)
    std::atomic<int32> restartFlags{0};
    std::atomic<bool> noteNamesChanged{false};      // ABI 5: a program list changed, or the program in use did
    std::vector<ParamID> programParams;             // set when the plugin is opened, read from any thread after
    bool isProgramParam(ParamID id) const { return std::find(programParams.begin(), programParams.end(), id) != programParams.end(); }
    bool active = false, processing = false;
    int maxFrames = 0;
    int latencySamples = 0;

    ~Vst3Plugin() override
    {
        guiDetach();
        deactivate();
        if (controller) controller->setComponentHandler(nullptr);
        midiMapping = nullptr;   // every plugin interface goes before the module does
        view = nullptr;
        processor = nullptr;
        controller = nullptr;
        component = nullptr;
        provider = nullptr;   // terminates and disconnects the component and controller
        module = nullptr;
    }

    bool open(const std::string& path, const std::string& id, std::string& err)
    {
        hostContext();
        module = VST3::Hosting::Module::create(path, err);
        if (!module) return false;
        auto factory = module->getFactory();
        std::string vendor = factory.info().vendor();
        for (auto& ci : factory.classInfos())
        {
            if (!isAudioClass(ci)) continue;
            if (!id.empty() && ci.ID().toString() != id && ci.name() != id) continue;
            fillInfo(ci, vendor, info);
            provider = owned(new PlugProvider(factory, ci, true));
            if (!provider->initialize())
            {
                err = "the plugin failed to initialize (component or controller)";
                return false;
            }
            component = provider->getComponentPtr();
            controller = provider->getControllerPtr();
            processor = U::cast<IAudioProcessor>(component);
            if (!component || !processor)
            {
                err = "no audio processor";
                return false;
            }
            if (!controller)
            {
                err = "no edit controller";
                return false;
            }
            handler = owned(new Handler(this));
            controller->setComponentHandler(handler);
            // The controller starts from the component's state, as hosts do.
            MemoryStream s;
            if (component->getState(&s) == kResultOk)
            {
                s.seek(0, IBStream::kIBSeekSet, nullptr);
                controller->setComponentState(&s);
            }
            int n = controller->getParameterCount();
            for (int i = 0; i < n; i++)         // the program-change parameters: a change of one may name the pitches differently (ABI 5)
            {
                ParameterInfo pi{};
                if (controller->getParameterInfo(i, pi) == kResultOk && (pi.flags & ParameterInfo::kIsProgramChange)) programParams.push_back(pi.id);
            }
            paramsIn.setMaxParameters(std::max(64, std::min(n, 4096)));
            paramsOut.setMaxParameters(std::max(64, std::min(n, 4096)));
            // An instrument by its category; or a plugin with notes in and no audio in. (Instruments
            // may have audio inputs too: Surge XT has one.)
            if (!info.is_instrument && component->getBusCount(kAudio, kInput) == 0 && component->getBusCount(kEvent, kInput) > 0)
                info.is_instrument = 1;
            return true;
        }
        err = id.empty() ? "no audio class in the module" : "class not found: " + id;
        return false;
    }

    bool activate(double rate, int maxFrames, bool offline, std::string& err) override
    {
        deactivate();
        if (maxFrames <= 0) { err = "maxFrames must be positive"; return false; }
        // Reports the plug-in made during the activation before (a render's last blocks) are history: drained later they would set the
        // controller, and through it the processor, back over the values the host sends on this activation (the engine's, the song's).
        { ParamRing::Item stale; while (toController.pop(stale)) {} }
        holdAll();
        int nIn = component->getBusCount(kAudio, kInput);
        int nOut = component->getBusCount(kAudio, kOutput);
        std::vector<SpeakerArrangement> ins(nIn), outs(nOut);
        for (int i = 0; i < nIn; i++) processor->getBusArrangement(kInput, i, ins[i]);
        for (int i = 0; i < nOut; i++) processor->getBusArrangement(kOutput, i, outs[i]);
        // The main input and output, and the first auxiliary input (the sidechain), are used, in stereo.
        mainIn = auxIn = mainOut = -1;
        for (int i = 0; i < nIn; i++)
        {
            BusInfo bi{};
            if (component->getBusInfo(kAudio, kInput, i, bi) != kResultOk) continue;
            if (bi.busType == kMain && mainIn < 0) mainIn = i;
            else if (bi.busType == kAux && auxIn < 0) auxIn = i;
        }
        if (nOut > 0) mainOut = 0;
        if (mainIn >= 0) ins[mainIn] = SpeakerArr::kStereo;
        if (auxIn >= 0) ins[auxIn] = SpeakerArr::kStereo;
        if (mainOut >= 0) outs[mainOut] = SpeakerArr::kStereo;
        SpeakerArrangement emptyIn = SpeakerArr::kEmpty, emptyOut = SpeakerArr::kEmpty;
        processor->setBusArrangements(nIn ? ins.data() : &emptyIn, nIn, nOut ? outs.data() : &emptyOut, nOut);
        if (mainIn >= 0) component->activateBus(kAudio, kInput, mainIn, true);
        if (auxIn >= 0) component->activateBus(kAudio, kInput, auxIn, true);
        for (int i = 0; i < nOut; i++) component->activateBus(kAudio, kOutput, i, true);
        for (int i = 0, nEv = component->getBusCount(kEvent, kInput); i < nEv; i++) component->activateBus(kEvent, kInput, i, true);
        for (int i = 0, nEv = component->getBusCount(kEvent, kOutput); i < nEv; i++) component->activateBus(kEvent, kOutput, i, true);

        ProcessSetup setup{offline ? kOffline : kRealtime, kSample32, maxFrames, rate};
        if (processor->setupProcessing(setup) != kResultOk)
        {
            err = "setupProcessing refused";
            return false;
        }
        if (component->setActive(true) != kResultOk)
        {
            err = "setActive refused";
            return false;
        }
        data.prepare(*component, maxFrames, kSample32);
        data.processMode = setup.processMode;
        data.inputEvents = &events;
        data.outputEvents = &eventsOut;
        data.inputParameterChanges = &paramsIn;
        data.outputParameterChanges = &paramsOut;
        data.processContext = &context;
        auxChannelsActive = auxIn >= 0 && auxIn < data.numInputs ? data.inputs[auxIn].numChannels : 0;
        context = ProcessContext{};
        context.sampleRate = rate;
        context.tempo = 120;
        context.timeSigNumerator = 4;
        context.timeSigDenominator = 4;
        // MIDI controllers reach a VST3 plugin as parameter changes, through the controller's mapping.
        midiMapping = U::cast<IMidiMapping>(controller);
        for (int c = 0; c < 16; c++)
            for (int k = 0; k < 130; k++)
            {
                ParamID id = 0;
                midiMap[c][k] = midiMapping && midiMapping->getMidiControllerAssignment(0, (int16)c, (CtrlNumber)k, id) == kResultTrue ? (int32)id : -1;
            }
        notes.clear();
        processor->setProcessing(true);   // some plugins answer kNotImplemented
        processing = true;
        this->maxFrames = maxFrames;
        active = true;
        latencySamples = (int)processor->getLatencySamples();
        return true;
    }

    void deactivate() override
    {
        if (!active) return;
        if (processing) processor->setProcessing(false);
        processing = false;
        component->setActive(false);
        data.unprepare();
        maxFrames = 0;
        active = false;
    }

    int channels(bool input) override
    {
        int bus = input ? mainIn : mainOut;
        if (active)
        {
            if (input) return bus >= 0 && bus < data.numInputs ? data.inputs[bus].numChannels : 0;
            return bus >= 0 && bus < data.numOutputs ? data.outputs[bus].numChannels : 0;
        }
        BusInfo bi{};
        int n = component->getBusCount(kAudio, input ? kInput : kOutput);
        for (int i = 0; i < n; i++)
            if (component->getBusInfo(kAudio, input ? kInput : kOutput, i, bi) == kResultOk && (!input || bi.busType == kMain))
                return bi.channelCount;
        return 0;
    }

    int auxChannels() override
    {
        if (active) return auxChannelsActive;
        int n = component->getBusCount(kAudio, kInput);
        for (int i = 0; i < n; i++)
        {
            BusInfo bi{};
            if (component->getBusInfo(kAudio, kInput, i, bi) == kResultOk && bi.busType == kAux) return bi.channelCount;
        }
        return 0;
    }

    int paramCount() override { return controller->getParameterCount(); }

    bool paramInfo(int index, np_param_info& out) override
    {
        ParameterInfo pi{};
        if (controller->getParameterInfo(index, pi) != kResultOk) return false;
        out.id = pi.id;
        out.steps = pi.stepCount;
        out.min = 0;
        out.max = 1;
        out.def = pi.defaultNormalizedValue;
        out.flags = 0;
        if (pi.flags & ParameterInfo::kCanAutomate) out.flags |= NP_PARAM_AUTOMATABLE;
        if (pi.stepCount > 0) out.flags |= NP_PARAM_STEPPED;
        if (pi.flags & ParameterInfo::kIsReadOnly) out.flags |= NP_PARAM_READONLY;
        if (pi.flags & ParameterInfo::kIsHidden) out.flags |= NP_PARAM_HIDDEN;
        if (pi.flags & ParameterInfo::kIsBypass) out.flags |= NP_PARAM_BYPASS;
        copyStr(out.name, sizeof out.name, utf8(pi.title));
        copyStr(out.units, sizeof out.units, utf8(pi.units));
        copyStr(out.module, sizeof out.module, std::to_string(pi.unitId));
        return true;
    }

    double paramGet(uint32_t id) override { return controller->getParamNormalized(id); }

    bool paramText(uint32_t id, double v, std::string& out) override
    {
        String128 s{};
        if (controller->getParamStringByValue(id, v, s) != kResultOk) return false;
        out = utf8(s);
        return true;
    }

    bool paramFromText(uint32_t id, const char* text, double& out) override
    {
        String128 s{};
        StringConvert::convert(std::string(text), s);
        ParamValue v = 0;
        if (controller->getParamValueByString(id, s, v) != kResultOk) return false;
        out = v;
        return true;
    }

    bool paramSet(uint32_t id, double v) override
    {
        controller->setParamNormalized(id, v);
        return toProcessor.pushShared(id, v);
    }

    // A plug-in may report a parameter's old value in its output changes after the host set it (its processor applies the
    // change later), and its first reports after a state load may still be defaults. Per parameter the host keeps the value
    // it put there until the plug-in confirms it (reports that same value) or has reported something else twelve times;
    // until then the plug-in's reports about that parameter are not forwarded. Counted in reports, not in time.
    struct Hold { std::atomic<int> left{0}; std::atomic<double> expected{0.0}; };
    std::unordered_map<uint32_t, int> holdIndex;   // built on the main thread (holdBuild); read-only on the audio thread
    std::unique_ptr<Hold[]> holds;
    void holdBuild()
    {
        if (holds) return;
        int32 n = controller->getParameterCount();
        holds.reset(new Hold[(size_t)std::max<int32>(n, 1)]);
        holdIndex.reserve((size_t)n * 2);
        for (int32 i = 0; i < n; i++)
        {
            ParameterInfo pi{};
            if (controller->getParameterInfo(i, pi) == kResultOk) holdIndex[pi.id] = i;
        }
    }
    void holdAll()   // the controller's values stand: after a state load or an activation
    {
        holdBuild();
        for (auto& kv : holdIndex)
        {
            holds[(size_t)kv.second].expected.store(controller->getParamNormalized(kv.first), std::memory_order_relaxed);
            holds[(size_t)kv.second].left.store(12, std::memory_order_relaxed);
        }
    }
    void noteSent(uint32_t id, double v)
    {
        auto it = holdIndex.find(id);
        if (it == holdIndex.end()) return;
        holds[(size_t)it->second].expected.store(v, std::memory_order_relaxed);
        holds[(size_t)it->second].left.store(12, std::memory_order_relaxed);
    }
    bool holdsReport(uint32_t id, double v)   // true: this report is not news
    {
        auto it = holdIndex.find(id);
        if (it == holdIndex.end()) return false;
        Hold& h = holds[(size_t)it->second];
        int left = h.left.load(std::memory_order_relaxed);
        if (left <= 0) return false;
        if (std::fabs(v - h.expected.load(std::memory_order_relaxed)) < 1e-6) { h.left.store(0, std::memory_order_relaxed); return false; }
        h.left.store(left - 1, std::memory_order_relaxed);
        return true;
    }

    void addParam(ParamID id, int32 offset, ParamValue v)
    {
        noteSent(id, v);
        int32 index = 0;
        if (auto* q = paramsIn.addParameterData(id, index))
        {
            int32 pi = 0;
            q->addPoint(offset, v, pi);
        }
    }

    static NoteExpressionValue exprNormalized(int type, double v)
    {
        switch (type)
        {
        case NP_EXPR_VOLUME: return std::min(1.0, std::max(0.0, v / 4.0));
        case NP_EXPR_TUNING: return std::min(1.0, std::max(0.0, (v + 120.0) / 240.0));
        default: return std::min(1.0, std::max(0.0, v));
        }
    }

    void addCc(int ch, int ctrl, int32 offset, double normalized)
    {
        int32 id = midiMap[ch & 15][ctrl];
        if (id >= 0) addParam((ParamID)id, offset, std::min(1.0, std::max(0.0, normalized)));
    }

    int process(np_process_io& io) override
    {
        const int frames = io.frames;
        io.out_count = 0;
        if (frames <= 0) return 0;
        float* const* out = io.out;
        const int outCh = io.out_ch;
        if (!active || frames > maxFrames)
        {
            const size_t n = (size_t)std::max(0, frames);
            if (out && n > 0)
                for (int c = 0; c < outCh; c++)
                    if (out[c]) std::memset(out[c], 0, sizeof(float) * n);
            return active ? -1 : 0;
        }
        for (int b = 0; b < data.numInputs; b++)
        {
            auto& bus = data.inputs[b];
            if (b == mainIn) foldIn(bus.channelBuffers32, bus.numChannels, io.in, io.in_ch, frames);
            else if (b == auxIn) foldIn(bus.channelBuffers32, bus.numChannels, io.aux, io.aux_ch, frames);
            else
                for (int c = 0; c < bus.numChannels; c++) std::memset(bus.channelBuffers32[c], 0, sizeof(float) * (size_t)frames);
            bus.silenceFlags = 0;
        }
        for (int b = 0; b < data.numOutputs; b++)
        {
            auto& bus = data.outputs[b];
            bus.silenceFlags = 0;
            for (int c = 0; c < bus.numChannels; c++)
                if (bus.channelBuffers32[c]) std::memset(bus.channelBuffers32[c], 0, sizeof(float) * (size_t)frames);
        }
        events.clear();
        eventsOut.clear();
        paramsIn.clearQueue();
        paramsOut.clearQueue();
        ParamRing::Item it;
        while (toProcessor.pop(it)) addParam(it.id, 0, it.value);
        for (int i = 0; i < io.nevents; i++)
        {
            const np_event& e = io.events[i];
            Event x{};
            x.busIndex = 0;
            x.sampleOffset = (int32)std::min<uint32_t>(e.frame, (uint32_t)(frames - 1));
            switch (e.type)
            {
            case NP_EV_NOTE_ON:
                x.type = Event::kNoteOnEvent;
                x.noteOn.channel = (int16)e.channel;
                x.noteOn.pitch = (int16)e.key;
                x.noteOn.velocity = (float)e.value;
                x.noteOn.noteId = e.note_id;
                events.addEvent(x);
                notes.noteOn(e.channel, e.key, e.note_id);
                break;
            case NP_EV_NOTE_OFF:
                x.type = Event::kNoteOffEvent;
                x.noteOff.channel = (int16)e.channel;
                x.noteOff.pitch = (int16)e.key;
                x.noteOff.velocity = (float)e.value;
                x.noteOff.noteId = e.note_id >= 0 ? e.note_id : notes.idOf(e.channel, e.key);
                events.addEvent(x);
                notes.noteOff(e.channel, e.key);
                break;
            case NP_EV_PARAM:
                dbgParam("host event", e.param_id, e.value);
                addParam(e.param_id, x.sampleOffset, e.value);
                toController.push(e.param_id, e.value);
                break;
            case NP_EV_CC: addCc(e.channel, e.key & 127, x.sampleOffset, e.value); break;
            case NP_EV_PITCH_BEND: addCc(e.channel, kPitchBend, x.sampleOffset, (e.value + 1.0) * 0.5); break;
            case NP_EV_CHANNEL_PRESSURE: addCc(e.channel, kAfterTouch, x.sampleOffset, e.value); break;
            case NP_EV_POLY_PRESSURE:
                x.type = Event::kPolyPressureEvent;
                x.polyPressure.channel = (int16)e.channel;
                x.polyPressure.pitch = (int16)e.key;
                x.polyPressure.pressure = (float)e.value;
                x.polyPressure.noteId = e.note_id >= 0 ? e.note_id : notes.idOf(e.channel, e.key);
                events.addEvent(x);
                break;
            case NP_EV_NOTE_EXPR:
                x.type = Event::kNoteExpressionValueEvent;
                x.noteExpressionValue.typeId = (NoteExpressionTypeID)(e.param_id == NP_EXPR_PRESSURE ? (uint32_t)kExpressionTypeID : std::min<uint32_t>(e.param_id, 5));
                x.noteExpressionValue.noteId = e.note_id >= 0 ? e.note_id : notes.idOf(e.channel, e.key);
                x.noteExpressionValue.value = exprNormalized((int)e.param_id, e.value);
                events.addEvent(x);
                break;
            case NP_EV_ALL_NOTES_OFF:
                notes.endAll([&](int c, int k, int id) {
                    Event o{};
                    o.type = Event::kNoteOffEvent;
                    o.sampleOffset = x.sampleOffset;
                    o.noteOff.channel = (int16)c;
                    o.noteOff.pitch = (int16)k;
                    o.noteOff.velocity = 0;
                    o.noteOff.noteId = id;
                    events.addEvent(o);
                });
                break;
            default: break;
            }
        }
        context.tempo = io.tempo > 0 ? io.tempo : 120;
        context.timeSigNumerator = io.tsig_num > 0 ? io.tsig_num : 4;
        context.timeSigDenominator = io.tsig_den > 0 ? io.tsig_den : 4;
        context.systemTime = std::chrono::duration_cast<std::chrono::nanoseconds>(
            std::chrono::steady_clock::now().time_since_epoch()).count();
        context.state = ProcessContext::kTempoValid | ProcessContext::kTimeSigValid |
                        ProcessContext::kContTimeValid | ProcessContext::kSystemTimeValid |
                        ProcessContext::kProjectTimeMusicValid | ProcessContext::kBarPositionValid |
                        (io.playing ? ProcessContext::kPlaying : 0);
        if (io.beat_pos >= 0) context.projectTimeMusic = io.beat_pos;
        else if (!io.playing) context.projectTimeMusic = 0.0;
        double beatsPerBar = 4.0 * (double)context.timeSigNumerator / (double)context.timeSigDenominator;
        context.barPositionMusic = beatsPerBar > 0.0 ? std::floor(context.projectTimeMusic / beatsPerBar) * beatsPerBar : 0.0;
        if (!io.playing) context.projectTimeSamples = 0;
        data.numSamples = frames;
        processor->process(data);
        if (io.playing) context.projectTimeSamples += frames;
        context.continousTimeSamples += frames;
        // What the plugin moved by itself (its own automation) goes to its controller, on the main thread.
        for (int32 i = 0, n = paramsOut.getParameterCount(); i < n; i++)
            if (auto* q = paramsOut.getParameterData(i))
            {
                int32 pc = q->getPointCount();
                int32 off = 0;
                ParamValue v = 0;
                if (pc > 0 && q->getPoint(pc - 1, off, v) == kResultOk)
                {
                    if (holdsReport(q->getParameterId(), v)) { dbgParam("plug-in output held back (the host's value stands)", q->getParameterId(), v); continue; }
                    dbgParam("plug-in output", q->getParameterId(), v);
                    toController.push(q->getParameterId(), v);
                }
            }
        // Its note output.
        io.out_count = 0;
        if (io.out_events)
            for (int32 i = 0, n = eventsOut.getEventCount(); i < n && io.out_count < io.out_cap; i++)
            {
                Event e{};
                if (eventsOut.getEvent(i, e) != kResultOk) continue;
                np_event& o = io.out_events[io.out_count];
                o = np_event{};
                o.frame = (uint32_t)std::max<int32>(0, e.sampleOffset);
                if (e.type == Event::kNoteOnEvent)
                {
                    o.type = NP_EV_NOTE_ON; o.channel = e.noteOn.channel; o.key = e.noteOn.pitch; o.note_id = e.noteOn.noteId; o.value = e.noteOn.velocity;
                }
                else if (e.type == Event::kNoteOffEvent)
                {
                    o.type = NP_EV_NOTE_OFF; o.channel = e.noteOff.channel; o.key = e.noteOff.pitch; o.note_id = e.noteOff.noteId; o.value = e.noteOff.velocity;
                }
                else continue;
                io.out_count++;
            }
        bool silent = true;
        int outBus = outSel.load(std::memory_order_relaxed);
        if (outBus < 0 || outBus >= data.numOutputs) outBus = mainOut;
        if (outBus >= 0 && outBus < data.numOutputs)
        {
            auto& bus = data.outputs[outBus];
            foldOut(out, outCh, (const float* const*)bus.channelBuffers32, bus.numChannels, frames);
            float peak = 0.0f;
            if (out)
                for (int c = 0; c < outCh; c++)
                    if (out[c])
                        for (int i = 0; i < frames; i++) peak = std::max(peak, std::fabs(out[c][i]));
            silent = !(peak > 0.0f);
        }
        else if (out)
            for (int c = 0; c < outCh; c++)
                if (out[c]) std::memset(out[c], 0, sizeof(float) * (size_t)frames);
        return silent ? 0 : 1;
    }

    // Parameter changes still queued for the processor (no block has run since) must reach it before its state is read:
    // a process call of zero samples carries them. The caller holds the host's gate: no process call is running.
    void flushPending()
    {
        if (!active) return;
        paramsIn.clearQueue();
        paramsOut.clearQueue();
        events.clear();
        eventsOut.clear();
        ParamRing::Item it;
        bool any = false;
        while (toProcessor.pop(it)) { addParam(it.id, 0, it.value); any = true; }
        if (!any) return;
        data.numSamples = 0;
        processor->process(data);
        paramsIn.clearQueue();
        paramsOut.clearQueue();
    }

    bool saveState(std::vector<uint8_t>& out) override
    {
        flushPending();
        MemoryStream cs, ks;
        if (component->getState(&cs) != kResultOk) return false;
        bool single = U::cast<IEditController>(component) != nullptr;
        if (!single) controller->getState(&ks);
        out.clear();
        out.insert(out.end(), {'N', 'P', 'S', 'T'});
        putU32(out, NP_FORMAT_VST3);
        putU32(out, (uint32_t)cs.getSize());
        out.insert(out.end(), cs.getData(), cs.getData() + cs.getSize());
        putU32(out, (uint32_t)ks.getSize());
        out.insert(out.end(), ks.getData(), ks.getData() + ks.getSize());
        return true;
    }

    bool loadState(const uint8_t* d, size_t size, std::string& err) override
    {
        const uint8_t* p = d;
        const uint8_t* end = d + size;
        uint32_t fmt = 0, clen = 0, klen = 0;
        if (size < 8 || std::memcmp(d, "NPST", 4) != 0) { err = "not a neoplug state"; return false; }
        p += 4;
        if (!getU32(p, end, fmt) || fmt != NP_FORMAT_VST3) { err = "not a VST3 state"; return false; }
        if (!getU32(p, end, clen) || (size_t)(end - p) < clen) { err = "truncated"; return false; }
        const uint8_t* comp = p;
        p += clen;
        if (!getU32(p, end, klen) || (size_t)(end - p) < klen) { err = "truncated"; return false; }
        const uint8_t* ctrl = p;
        // The state is authoritative: parameter changes queued before it (the song's defaults) must not land on top of it.
        { ParamRing::Item stale; while (toProcessor.pop(stale)) {} while (toController.pop(stale)) {} while (fromEditor.pop(stale)) {} }
        MemoryStream cs((void*)comp, (TSize)clen);
        if (component->setState(&cs) != kResultOk) { err = "the component refused its state"; return false; }
        cs.seek(0, IBStream::kIBSeekSet, nullptr);
        controller->setComponentState(&cs);
        if (klen > 0 && U::cast<IEditController>(component) == nullptr)
        {
            MemoryStream ks((void*)ctrl, (TSize)klen);
            controller->setState(&ks);
        }
        // Some controllers (JUCE's) keep the values a host set earlier and apply them to the processor in the next process call,
        // on top of the state just loaded. Setting every parameter to what the state says replaces those.
        {
            int32 n = controller->getParameterCount();
            for (int32 i = 0; i < n; i++)
            {
                ParameterInfo pi{};
                if (controller->getParameterInfo(i, pi) != kResultOk || (pi.flags & ParameterInfo::kIsReadOnly)) continue;
                controller->setParamNormalized(pi.id, controller->getParamNormalized(pi.id));
            }
        }
        holdAll();
        return true;
    }

    int latency() override { return (int)processor->getLatencySamples(); }

    int tail() override
    {
        uint32 t = processor->getTailSamples();
        return t == kInfiniteTail ? -1 : (int)t;
    }

    void idle() override
    {
        ParamRing::Item it;
        while (toController.pop(it)) { dbgParam("controller set", it.id, it.value); controller->setParamNormalized(it.id, it.value); if (isProgramParam(it.id)) noteNamesChanged = true; }
        while (fromEditor.pop(it)) { dbgParam("controller set (edit)", it.id, it.value); controller->setParamNormalized(it.id, it.value); }
    }

    int poll() override
    {
        int32 flags = restartFlags.exchange(0);
        int r = 0;
        if (flags & kLatencyChanged) { latencySamples = (int)processor->getLatencySamples(); r |= NP_POLL_LATENCY; }
        if (flags & (kParamTitlesChanged | kParamValuesChanged)) r |= NP_POLL_PARAMS;
        if (flags & (kReloadComponent | kIoChanged)) r |= NP_POLL_RESTART;
        // The program in use may be a different one now (its parameter's value changed): its pitch names may be too.
        if (noteNamesChanged.exchange(false) || (flags & kParamValuesChanged)) r |= NP_POLL_NOTE_NAMES;
        return r;
    }

    /// The program the unit's program-change parameter selects (its normalized value over its steps), 0 when it has none. Main thread.
    int32 currentProgram(UnitID unit)
    {
        if (!controller) return 0;
        int32 count = controller->getParameterCount();
        for (int32 i = 0; i < count; i++)
        {
            ParameterInfo pi{};
            if (controller->getParameterInfo(i, pi) != kResultOk) continue;
            if (!(pi.flags & ParameterInfo::kIsProgramChange) || pi.unitId != unit) continue;
            return (int32)std::lround(controller->getParamNormalized(pi.id) * pi.stepCount);
        }
        return 0;
    }

    /// The plugin's pitch names for the program in use (IUnitInfo on its controller, or its component): see np_vst3_names.h.
    int noteNames(std::vector<np_note_name>& out) override
    {
        auto units = U::cast<IUnitInfo>(controller);
        if (!units) units = U::cast<IUnitInfo>(component);
        if (!units) return 0;
        return readVst3PitchNames(units.get(), [this](UnitID unit, ProgramListID) { return currentProgram(unit); }, out);
    }

    double paramPlain(uint32_t id, double v) override { return controller->normalizedParamToPlain(id, v); }

    void reset() override
    {
        if (!active) return;
        notes.clear();
        processor->setProcessing(false);
        component->setActive(false);
        component->setActive(true);
        processor->setProcessing(true);
    }

    static FIDString platformType(const char* api)
    {
        std::string a = api ? api : "";
        if (a == "nsview") return kPlatformTypeNSView;
        if (a == "hwnd") return kPlatformTypeHWND;
        if (a == "x11") return kPlatformTypeX11EmbedWindowID;
        return nullptr;
    }

    int guiSupport(const char* api) override
    {
        FIDString t = platformType(api);
        if (!t) return 0;
        trace("vst3: createView");
        if (!view) view = owned(controller->createView(ViewType::kEditor));
        if (!view) return 0;
        // A VST3 view embeds in a parent; a floating window is the host's own window around it.
        return view->isPlatformTypeSupported(t) == kResultTrue ? 3 : 0;
    }

    bool attached = false;

    bool guiAttach(void* parent, const char* api, int& w, int& h, std::string& err) override
    {
        FIDString t = platformType(api);
        if (!t) { err = "unknown window API"; return false; }
        if (!view) view = owned(controller->createView(ViewType::kEditor));
        if (!view) { err = "the plugin has no editor"; return false; }
        if (view->isPlatformTypeSupported(t) != kResultTrue) { err = std::string("editor does not support ") + t; return false; }
        if (!frame) frame = owned(new Frame(this));
        trace("vst3: setFrame");
        view->setFrame(frame);
        if (guiScale != 1.0)
        {
            auto scale = U::cast<IPlugViewContentScaleSupport>(view);
            if (scale) scale->setContentScaleFactor((float)guiScale);
        }
        trace("vst3: attached()");
        if (view->attached(parent, t) != kResultOk) { err = "attached() failed"; return false; }
        trace("vst3: attached() returned");
        attached = true;
        ViewRect r{};
        view->getSize(&r);
        w = r.getWidth();
        h = r.getHeight();
        return true;
    }

    void guiDetach() override
    {
        if (view)
        {
            if (attached) view->removed();
            view->setFrame(nullptr);
            attached = false;
            view = nullptr;
        }
    }

    bool guiSize(int& w, int& h) override
    {
        if (!view) return false;
        ViewRect r{};
        if (view->getSize(&r) != kResultOk) return false;
        w = r.getWidth();
        h = r.getHeight();
        return true;
    }

    bool guiCanResize() override { return view && view->canResize() == kResultTrue; }

    bool guiSetSize(int& w, int& h) override
    {
        if (!view) return false;
        ViewRect r(0, 0, w, h);
        if (view->checkSizeConstraint(&r) == kResultOk) { w = r.getWidth(); h = r.getHeight(); }
        else r = ViewRect(0, 0, w, h);
        if (frame) frame->hostResizing = true;
        tresult t = view->onSize(&r);
        if (frame) frame->hostResizing = false;
        return t == kResultOk || t == kResultTrue;
    }

    void guiSetScale(double scale) override
    {
        Plugin::guiSetScale(scale);
        if (view)
        {
            auto sc = U::cast<IPlugViewContentScaleSupport>(view);
            if (sc) sc->setContentScaleFactor((float)guiScale);
        }
    }

    // Output buses (ABI 3): every bus the plugin has is active; np_process_ex's out takes the selected one.
    int outCount() override { return component ? component->getBusCount(kAudio, kOutput) : 0; }

    bool outInfo(int index, std::string& name, int& channels) override
    {
        BusInfo bi{};
        if (!component || component->getBusInfo(kAudio, kOutput, index, bi) != kResultOk) return false;
        name = utf8(bi.name);
        channels = bi.channelCount;
        return true;
    }
};

tresult PLUGIN_API Handler::performEdit(ParamID id, ParamValue v)
{
    dbgParam("controller edit", id, v);
    owner->toProcessor.pushShared(id, v);
    if (owner->isProgramParam(id)) owner->noteNamesChanged = true;     // another program: maybe other pitch names
    // A plug-in that is its own controller, like a clap-wrapper module, does not set the value it reports: the host's component handler
    // is the one that has to (the controller's own getParamNormalized is what Neo Plug's slots read). Done in idle(), on the main thread.
    owner->fromEditor.pushShared(id, v);
    return kResultOk;
}

tresult PLUGIN_API Handler::notifyProgramListChange(ProgramListID, int32)
{
    owner->noteNamesChanged = true;
    return kResultOk;
}

tresult PLUGIN_API Handler::restartComponent(int32 flags)
{
    owner->restartFlags |= flags;
    return kResultOk;
}

Plugin* vst3Open(const std::string& path, const std::string& id, std::string& err)
{
    auto* p = new Vst3Plugin();
    if (!p->open(path, id, err))
    {
        delete p;
        return nullptr;
    }
    return p;
}

} // namespace np
