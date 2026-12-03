using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text;

namespace WinCrashDoctor.Stress
{
    /// <summary>
    /// Self-contained HTML report of a stability run (a certificate when a certificate plan passed completely):
    /// verdict, every stage with its options, result, sensor peaks and advice, and the system information.
    /// Written in the display language; nothing is uploaded anywhere.
    /// </summary>
    public static class StressReport
    {
        private static string H(string s) { return WebUtility.HtmlEncode(Localizer.Render(s ?? "")); }

        public static string OutcomeLabel(StressOutcome o)
        {
            switch (o)
            {
                case StressOutcome.Passed: return Localizer.S("stress.passed");
                case StressOutcome.Warning: return Localizer.S("stress.watch_out");
                case StressOutcome.Failed: return Localizer.S("stress.failed");
                case StressOutcome.Interrupted: return Localizer.S("stress.pc_crashed");
                case StressOutcome.Stopped: return Localizer.S("stress.stopped");
                default: return Localizer.S("stress.not_tested");
            }
        }

        public static string Html(StressRunRecord rec, List<SysInfoSection> sys, string verdict)
        {
            var sb = new StringBuilder();
            string title = StressText.PlanTitle(rec.Plan, rec.Level);
            bool cert = rec.Level >= 0;
            string tone = rec.AnyFailure ? "bad" : (rec.Certified || (!cert && rec.Completed && rec.Stages.All(s => s.Outcome == StressOutcome.Passed)) ? "good" : "warn");
            sb.Append("<!doctype html><html lang=\"").Append(Localizer.Code(Localizer.Current)).Append("\"><head><meta charset=\"utf-8\">");
            sb.Append("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\"><title>").Append(H(title)).Append(" · Dump Finder</title><style>");
            sb.Append(":root{--bg:#f6f7f9;--card:#fff;--fg:#1b1f24;--mut:#5b6573;--line:#e3e6ea;--good:#137a3a;--goodbg:#e6f4ea;--warn:#8a5a00;--warnbg:#fff4d6;--bad:#b42318;--badbg:#fde8e6;--acc:#4b55c8}");
            sb.Append("@media (prefers-color-scheme:dark){:root{--bg:#14161a;--card:#1d2026;--fg:#e8eaed;--mut:#a0a8b4;--line:#2c3038;--good:#5fd38a;--goodbg:#173322;--warn:#f0c060;--warnbg:#3a2f14;--bad:#ff8a80;--badbg:#3b1d1b;--acc:#9aa2ff}}");
            sb.Append("body{margin:0;background:var(--bg);color:var(--fg);font:14px/1.5 'Segoe UI',system-ui,sans-serif}main{max-width:980px;margin:0 auto;padding:28px 16px}");
            sb.Append("h1{font-size:24px;margin:0 0 4px}h2{font-size:16px;margin:26px 0 10px}.mut{color:var(--mut)}.card{background:var(--card);border:1px solid var(--line);border-radius:12px;padding:16px 18px;margin:10px 0}");
            sb.Append(".verdict{font-size:17px;font-weight:600}.good{color:var(--good)}.warn{color:var(--warn)}.bad{color:var(--bad)}");
            sb.Append(".badge{display:inline-block;border-radius:999px;padding:3px 12px;font-weight:600;font-size:12px;margin-left:8px}.b-good{background:var(--goodbg);color:var(--good)}.b-warn{background:var(--warnbg);color:var(--warn)}.b-bad{background:var(--badbg);color:var(--bad)}");
            sb.Append("table{border-collapse:collapse;width:100%}td,th{text-align:left;vertical-align:top;padding:6px 8px;border-bottom:1px solid var(--line)}th{color:var(--mut);font-weight:600;font-size:12px}");
            sb.Append(".peaks{font-size:12px;color:var(--mut)}.advice{margin-top:6px;padding:8px 10px;border-radius:8px;background:var(--bg);font-size:13px}.kv td:first-child{color:var(--mut);width:34%}");
            sb.Append("</style></head><body><main>");

            sb.Append("<h1>").Append(H(title));
            if (cert)
                sb.Append("<span class=\"badge ").Append(rec.Certified ? "b-good" : "b-bad").Append("\">")
                  .Append(H(rec.Certified ? Localizer.S("stress_report.certified") : Localizer.S("stress_report.not_certified"))).Append("</span>");
            sb.Append("</h1><div class=\"mut\">").Append(H(rec.Time.ToString("F", Localizer.Culture))).Append(" · Dump Finder ").Append(H(UpdateChecker.CurrentVersionText)).Append("</div>");
            sb.Append("<div class=\"card\"><div class=\"verdict ").Append(tone).Append("\">").Append(H(verdict)).Append("</div>");
            double total = rec.Stages.Sum(s => s.DurationSec);
            sb.Append("<div class=\"mut\">").Append(H(Localizer.F("stress_report.summary_line", rec.Stages.Count(s => s.Outcome == StressOutcome.Passed), rec.Stages.Count,
                FormatDuration(total)))).Append("</div></div>");

            sb.Append("<h2>").Append(H(Localizer.S("stress_report.stages"))).Append("</h2><div class=\"card\"><table><tr><th>#</th><th>")
              .Append(H(Localizer.S("stress_report.test"))).Append("</th><th>").Append(H(Localizer.S("stress_report.result"))).Append("</th></tr>");
            int i = 0;
            foreach (StressStageResult r in rec.Stages)
            {
                i++;
                string cls = r.Outcome == StressOutcome.Passed ? "good" : (r.Outcome == StressOutcome.Failed || r.Outcome == StressOutcome.Interrupted ? "bad" : "warn");
                sb.Append("<tr><td>").Append(i).Append("</td><td><b>").Append(H(StressText.StageName(r.Kind))).Append("</b>");
                if (!string.IsNullOrEmpty(r.Variant)) sb.Append("<div class=\"mut\">").Append(H(r.Variant)).Append("</div>");
                if (r.DurationSec > 0) sb.Append("<div class=\"mut\">").Append(H(FormatDuration(r.DurationSec))).Append("</div>");
                sb.Append("</td><td><span class=\"").Append(cls).Append("\"><b>").Append(H(OutcomeLabel(r.Outcome))).Append("</b></span>");
                if (!string.IsNullOrEmpty(r.Summary)) sb.Append("<div>").Append(H(r.Summary)).Append("</div>");
                if (r.Peaks != null && r.Peaks.Count > 0) sb.Append("<div class=\"peaks\">").Append(H(string.Join(" · ", r.Peaks.Select(p => Localizer.Render(p))))).Append("</div>");
                if (r.LastSensors != null && r.LastSensors.Count > 0) sb.Append("<div class=\"advice\">").Append(H(string.Join(" · ", r.LastSensors.Select(p => Localizer.Render(p))))).Append("</div>");
                if (!string.IsNullOrEmpty(r.Advice)) sb.Append("<div class=\"advice\">").Append(H(r.Advice)).Append("</div>");
                sb.Append("</td></tr>");
            }
            sb.Append("</table></div>");

            if (sys != null && sys.Count > 0)
            {
                sb.Append("<h2>").Append(H(Localizer.S("stress_report.system"))).Append("</h2>");
                foreach (SysInfoSection s in sys)
                {
                    sb.Append("<div class=\"card\"><b>").Append(H(s.Title)).Append("</b><table class=\"kv\">");
                    foreach (var kv in s.Rows) sb.Append("<tr><td>").Append(H(kv.Key)).Append("</td><td>").Append(H(kv.Value)).Append("</td></tr>");
                    sb.Append("</table></div>");
                }
            }
            sb.Append("<p class=\"mut\">").Append(H(Localizer.S("stress_report.footer"))).Append("</p></main></body></html>");
            return sb.ToString();
        }

        public static string FormatDuration(double sec)
        {
            var ts = TimeSpan.FromSeconds(sec);
            if (ts.TotalSeconds < 60) return Math.Max(1, (int)Math.Round(ts.TotalSeconds)) + " s";
            if (ts.TotalHours >= 1) return string.Format("{0} h {1:00}", (int)ts.TotalHours, ts.Minutes);
            return Math.Max(1, (int)Math.Round(ts.TotalMinutes)) + " min";
        }
    }
}
