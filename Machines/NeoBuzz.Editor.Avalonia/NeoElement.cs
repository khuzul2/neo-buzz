// Fork (docs/specs/studio-mvp.md S1): the base of the kit's code-drawn controls on Avalonia, in
// WPF's shape: OnRender(DrawingContext) and the mouse callbacks (OnMouseLeftButtonDown…), raised
// from Avalonia's pointer events. The kit's controls port from WPF line for line on it, and so do
// the editors' own (Neo EQ's band tabs, Neo FM6's algorithm), as FrameworkElement (WpfNames.cs).

using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Rendering;
using Avalonia.VisualTree;

namespace NeoBuzz.Editor
{
    internal class NeoElement : Control, ICustomHitTest
    {
        IPointer pointer;

        /// <summary>The tooltip, as WPF's property (Avalonia's attached ToolTip.Tip).</summary>
        public object ToolTip
        {
            get => Avalonia.Controls.ToolTip.GetTip(this);
            set => Avalonia.Controls.ToolTip.SetTip(this, value);
        }

        /// <summary>The whole box takes the pointer, not only what is drawn.</summary>
        public bool HitTest(Point point) => new Rect(Bounds.Size).Contains(point);

        public sealed override void Render(DrawingContext context) => OnRender(context);

        protected virtual void OnRender(DrawingContext dc)
        {
        }

        protected virtual void OnMouseEnter(MouseEventArgs e)
        {
        }

        protected virtual void OnMouseLeave(MouseEventArgs e)
        {
        }

        protected virtual void OnMouseMove(MouseEventArgs e)
        {
        }

        protected virtual void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
        }

        protected virtual void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
        }

        protected virtual void OnMouseRightButtonDown(MouseButtonEventArgs e)
        {
        }

        protected virtual void OnMouseWheel(MouseWheelEventArgs e)
        {
        }

        protected void CaptureMouse() => pointer?.Capture(this);

        protected void ReleaseMouseCapture()
        {
            if (IsMouseCaptured) pointer.Capture(null);
        }

        protected bool IsMouseCaptured => pointer != null && ReferenceEquals(pointer.Captured, this);

        /// <summary>Optional child-context undo history (e.g. a per-track row context), overriding the enclosing editor's.</summary>
        internal ParamEdits OwnEdits { get; set; }

        /// <summary>The undo history of the editor this control is in (null outside one).</summary>
        internal ParamEdits Edits => OwnEdits ?? this.FindAncestorOfType<NeoEditor>()?.Context?.Edits;

        bool keyFocus;

        /// <summary>True while the control has the focus because the keyboard (Tab, arrows) gave it, not the pointer (as :focus-visible).</summary>
        protected bool HasKeyFocus => keyFocus && IsFocused;

        protected override void OnGotFocus(FocusChangedEventArgs e)
        {
            base.OnGotFocus(e);
            keyFocus = e.NavigationMethod is NavigationMethod.Tab or NavigationMethod.Directional;
            InvalidateVisual();
        }

        protected override void OnLostFocus(FocusChangedEventArgs e)
        {
            base.OnLostFocus(e);
            keyFocus = false;
            InvalidateVisual();
        }

        /// <summary>The ring a control with the keyboard focus draws inside <paramref name="area"/> (P5a).</summary>
        protected void DrawFocusRing(DrawingContext dc, Rect area)
        {
            if (HasKeyFocus) dc.DrawRectangle(null, new Pen(NeoBuzz.Editor.Theme.Text, 2), area.Deflate(1), 4, 4);
        }

        protected override void OnPointerEntered(PointerEventArgs e)
        {
            base.OnPointerEntered(e);
            OnMouseEnter(new MouseEventArgs(e));
        }

        protected override void OnPointerExited(PointerEventArgs e)
        {
            base.OnPointerExited(e);
            OnMouseLeave(new MouseEventArgs(e));
        }

        protected override void OnPointerMoved(PointerEventArgs e)
        {
            base.OnPointerMoved(e);
            OnMouseMove(new MouseEventArgs(e));
        }

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            base.OnPointerPressed(e);
            pointer = e.Pointer;
            var kind = e.GetCurrentPoint(this).Properties.PointerUpdateKind;
            if (kind == PointerUpdateKind.LeftButtonPressed) OnMouseLeftButtonDown(new MouseButtonEventArgs(e, e.ClickCount));
            else if (kind == PointerUpdateKind.RightButtonPressed) OnMouseRightButtonDown(new MouseButtonEventArgs(e, e.ClickCount));
        }

        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            base.OnPointerReleased(e);
            if (e.InitialPressMouseButton == MouseButton.Left) OnMouseLeftButtonUp(new MouseButtonEventArgs(e, 1));
        }

        protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
        {
            base.OnPointerWheelChanged(e);
            OnMouseWheel(new MouseWheelEventArgs(e));
        }
    }
    /// <summary>
    /// "Applies when" (UX13, Params.def's `when` lines): a control for a parameter that does nothing with the others as they are
    /// draws its dimmed face (<see cref="Tokens.DimmedOpacity"/>) and stays editable (it keeps its pointer and tooltip: a value set now is stored either way), and its
    /// tooltip says when it applies; it is lit again when the parameter applies. A machine without rules (<see cref="EditorContext.HasRules"/>) is left alone.
    /// </summary>
    internal static class AppliesDim
    {
        /// <summary>Makes <paramref name="control"/> follow whether parameter <paramref name="index"/> applies.</summary>
        public static void Follow(Control control, EditorContext ctx, int index)
        {
            if (!ctx.HasRules) return;
            if (ctx.WhenOf(index) is { } when)
            {
                var tip = Avalonia.Controls.ToolTip.GetTip(control) as string;
                Avalonia.Controls.ToolTip.SetTip(control, string.IsNullOrEmpty(tip) ? when : tip + "\n" + when);
            }
            bool? shown = null;
            void Show()
            {
                bool applies = ctx.Applies(index);
                if (shown == applies) return;
                shown = applies;
                Apply(control, applies);
            }
            ctx.Changed += Show;
            Show();
        }

        /// <summary>Visual dimming opacity for bypassed stages and inactive dependent control groups.</summary>
        public const double InactiveOpacity = 0.42;

        /// <summary>Draws a control lit (it applies) or dimmed; the pointer is never taken away.</summary>
        public static void Apply(Control control, bool applies)
        {
            control.Opacity = applies ? 1 : Tokens.DimmedOpacity;
        }

        /// <summary>Dims an inactive stage or dependent control group to <paramref name="inactiveOpacity"/> while keeping pointer and tooltip access.</summary>
        public static void ApplyInactive(Control control, bool active, double inactiveOpacity = InactiveOpacity)
        {
            control.Opacity = active ? 1 : inactiveOpacity;
        }

        /// <summary>Follows an active predicate on <paramref name="ctx"/>, updating whenever parameters change.</summary>
        public static void Follow(Control control, EditorContext ctx, Func<bool> active, double inactiveOpacity = InactiveOpacity)
        {
            if (control == null || active == null) return;
            bool? shown = null;
            void Show()
            {
                bool on = active();
                if (shown == on) return;
                shown = on;
                ApplyInactive(control, on, inactiveOpacity);
            }
            if (ctx != null) ctx.Changed += Show;
            Show();
        }
    }
}
