using System;using System.Threading;
bool stop=false;var t=new Thread(()=>{while(!Volatile.Read(ref stop)){GC.Collect(0);Thread.Sleep(1);}});
object keep=new byte[100];double x=1;
foreach(bool gc in new[]{false,true}){if(gc)t.Start();int jumps=0;long max=0;var sw=System.Diagnostics.Stopwatch.StartNew();long n=0;
while(sw.ElapsedMilliseconds<6000){keep=new byte[200];long a=GC.GetAllocatedBytesForCurrentThread();for(int i=0;i<3000;i++)x=Math.Sin(x)+1;long d=GC.GetAllocatedBytesForCurrentThread()-a;n++;if(d!=0){jumps++;max=Math.Max(max,d);}}
Console.WriteLine($"gc={gc} measures={n} nonzero={jumps} max={max} gcs={GC.CollectionCount(0)}");}
stop=true;
