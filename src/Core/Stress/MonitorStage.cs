using System;
using System.Linq;

namespace WinCrashDoctor.Stress
{
    /// <summary>
    /// "Monitoring only": no load of its own. Records every sensor and watches Windows for hardware errors (WHEA,
    /// GPU driver resets, storage errors) while the user runs a game or their own workload — the way to catch a
    /// problem that only shows up in one application.
    /// </summary>
    internal static class MonitorStage
    {
        public static StressStageResult Run(StageContext ctx)
        {
            SensorHub hub = SensorHub.Instance;
            while (!ctx.ShouldStop)
            {
                ctx.Sleep(1000);
                SensorValue gpuT = hub.GpuTemp;
                double gpuTemp = !double.IsNaN(ctx.Gpu.TempC) ? ctx.Gpu.TempC : (gpuT != null ? gpuT.Value : double.NaN);
                double cpuW = ctx.CpuTemp != null ? ctx.CpuTemp.PowerW : double.NaN;
                SensorValue gpuP = hub.GpuPower;
                double gpuW = !double.IsNaN(ctx.Gpu.PowerW) ? ctx.Gpu.PowerW : (gpuP != null ? gpuP.Value : double.NaN);
                double total = (double.IsNaN(cpuW) ? 0 : cpuW) + (double.IsNaN(gpuW) ? 0 : gpuW);
                int sensors = hub.Snapshot().Count;
                var tiles = new[]
                {
                    ctx.CpuTempTile(),
                    StressTile.Make(StressText.GpuTemp, double.IsNaN(gpuTemp) ? StressText.NotAvailable : gpuTemp.ToString("0") + " °C",
                        Localizer.F("monitor.sensors_read", sensors)),
                    StressTile.Make(Localizer.S("monitor.power"), total > 0 ? total.ToString("0") + " W" : StressText.NotAvailable, Localizer.S("monitor.cpu_plus_gpu")),
                    ctx.ErrorTile(0)
                };
                ctx.Publish(Localizer.S("monitor.status"), tiles, ctx.CpuTempValue, gpuTemp, Localizer.S("monitor.legend"));
            }
            int n = hub.Snapshot().Count;
            return StressAdvice.Passed(ctx, Localizer.F("monitor.passed", n));
        }
    }
}
