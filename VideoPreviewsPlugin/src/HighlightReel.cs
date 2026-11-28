using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Playnite.SDK;

namespace ReskinVideoPreviews
{
    /// <summary>
    /// Turns a full trailer / gameplay video into a fast-paced highlight reel: several short shots,
    /// each starting on a real scene cut, spread over the whole video, skipping intro logos, end cards
    /// and black frames. A continuous slice of the soundtrack runs underneath.
    /// </summary>
    public static class HighlightReel
    {
        private static readonly ILogger logger = LogManager.GetLogger();
        private static readonly CultureInfo inv = CultureInfo.InvariantCulture;

        public class Analysis
        {
            public double Duration;
            public bool HasAudio;
            public List<double> Cuts = new List<double>();
            public List<KeyValuePair<double, double>> Black = new List<KeyValuePair<double, double>>();
            /// <summary>(time, motion) samples twice a second; motion = mean luma difference to the previous sample.</summary>
            public List<KeyValuePair<double, double>> Motion = new List<KeyValuePair<double, double>>();
            public double MaxMotion;
            /// <summary>(time, average luma 0..255) samples twice a second.</summary>
            public List<KeyValuePair<double, double>> Brightness = new List<KeyValuePair<double, double>>();
            public double MedianBrightness;

            /// <summary>
            /// True if [start, end] is much darker than the video overall, e.g. a text card on black
            /// (review quotes, ratings, "available now") that blackdetect doesn't catch.
            /// </summary>
            public bool IsDark(double start, double end)
            {
                var samples = Brightness.Where(b => b.Key >= start && b.Key <= end).Select(b => b.Value).ToList();
                if (samples.Count == 0) return false;
                return samples.Average() < Math.Max(18.0, MedianBrightness * 0.45);
            }

            /// <summary>Average motion in [start, end], normalized to 0..1 for this video.</summary>
            public double MotionBetween(double start, double end)
            {
                if (MaxMotion <= 0) return 0;
                var samples = Motion.Where(m => m.Key >= start && m.Key <= end).Select(m => m.Value).ToList();
                return samples.Count == 0 ? 0 : samples.Average() / MaxMotion;
            }
        }

        public class Segment
        {
            public double Start;
            public double End;
        }

        /// <summary>Scene-cut, black-frame and motion analysis on a downscaled decode (fast).</summary>
        public static Analysis Analyze(string ffmpeg, string file)
        {
            // Branch 1: scene > 0.3 marks hard cuts; blackdetect finds fades / black title gaps.
            // Branch 2: 2 samples per second, YDIF = how much the picture changed (action vs. static menus/talking).
            var graph = "[0:v:0]scale=192:-2,split[a][b];" +
                        "[a]blackdetect=d=0.15:pix_th=0.12,select='gt(scene,0.3)',showinfo[o1];" +
                        "[b]fps=2,signalstats,metadata=print:key=lavfi.signalstats.YDIF,metadata=print:key=lavfi.signalstats.YAVG[o2]";
            var args = string.Format(
                "-hide_banner -nostats -i \"{0}\" -filter_complex \"{1}\" -map \"[o1]\" -f null - -map \"[o2]\" -f null -",
                file, graph);
            string stdout, stderr;
            if (!VideoService.RunProcess(ffmpeg, args, 300, out stdout, out stderr)) return null;

            var a = new Analysis();
            var dur = Regex.Match(stderr, @"Duration:\s*(\d+):(\d+):(\d+(?:\.\d+)?)");
            if (dur.Success)
            {
                a.Duration = int.Parse(dur.Groups[1].Value) * 3600 + int.Parse(dur.Groups[2].Value) * 60
                    + double.Parse(dur.Groups[3].Value, inv);
            }
            a.HasAudio = Regex.IsMatch(stderr, @"Stream #0:\d+.*?: Audio:");

            double lastMetaTime = -1;
            foreach (var rawLine in stderr.Split('\n'))
            {
                var line = rawLine.TrimEnd('\r');
                Match m;
                if (line.Contains("Parsed_showinfo") && (m = Regex.Match(line, @"pts_time:\s*([\d.]+)")).Success)
                {
                    a.Cuts.Add(double.Parse(m.Groups[1].Value, inv));
                }
                else if (line.Contains("Parsed_metadata") && (m = Regex.Match(line, @"pts_time:\s*([\d.]+)")).Success)
                {
                    lastMetaTime = double.Parse(m.Groups[1].Value, inv);
                }
                else if (lastMetaTime >= 0 && (m = Regex.Match(line, @"lavfi\.signalstats\.YDIF=([\d.]+)")).Success)
                {
                    a.Motion.Add(new KeyValuePair<double, double>(lastMetaTime, double.Parse(m.Groups[1].Value, inv)));
                }
                else if (lastMetaTime >= 0 && (m = Regex.Match(line, @"lavfi\.signalstats\.YAVG=([\d.]+)")).Success)
                {
                    a.Brightness.Add(new KeyValuePair<double, double>(lastMetaTime, double.Parse(m.Groups[1].Value, inv)));
                }
                else if ((m = Regex.Match(line, @"black_start:\s*([\d.]+)\s+black_end:\s*([\d.]+)")).Success)
                {
                    a.Black.Add(new KeyValuePair<double, double>(double.Parse(m.Groups[1].Value, inv), double.Parse(m.Groups[2].Value, inv)));
                }
            }
            a.Cuts.Sort();
            if (a.Motion.Count > 0)
            {
                // 95th percentile instead of max, so a single flash frame doesn't flatten everything else.
                var sorted = a.Motion.Select(x => x.Value).OrderBy(x => x).ToList();
                a.MaxMotion = Math.Max(0.001, sorted[(int)Math.Min(sorted.Count - 1, Math.Floor(sorted.Count * 0.95))]);
            }
            if (a.Brightness.Count > 0)
            {
                var sortedB = a.Brightness.Select(x => x.Value).OrderBy(x => x).ToList();
                a.MedianBrightness = sortedB[sortedB.Count / 2];
            }
            return a.Duration > 0 ? a : null;
        }

        /// <summary>Pick <paramref name="count"/> shots of <paramref name="length"/> seconds spread across the video.</summary>
        public static List<Segment> PickSegments(Analysis a, int count, double length)
        {
            var result = new List<Segment>();
            double dur = a.Duration;
            // Skip publisher logos / ratings at the start and title / store end cards at the end.
            double winStart = Math.Min(Math.Max(3.0, dur * 0.07), dur * 0.3);
            double winEnd = dur - Math.Max(4.0, dur * 0.12);
            if (winEnd - winStart < count * length * 1.1)
            {
                winStart = Math.Min(2.0, dur * 0.05);
                winEnd = dur - Math.Min(3.0, dur * 0.08);
            }
            double usable = winEnd - winStart;
            if (usable < length * 2) return result;
            count = Math.Max(2, Math.Min(count, (int)(usable / (length * 1.1))));

            Func<double, double, bool> hitsBlack = (s, e) => a.Black.Any(b => b.Key < e - 0.2 && b.Value > s + 0.2);
            Func<double, double> shotLength = t =>
            {
                var next = a.Cuts.FirstOrDefault(c => c > t + 0.05);
                return next > 0 ? next - t : dur - t;
            };

            double bin = usable / count;
            double lastEnd = -1;
            for (int i = 0; i < count; i++)
            {
                double bs = winStart + i * bin;
                double be = bs + bin;
                double earliest = Math.Max(bs, lastEnd + 0.3);

                // Within this part of the video, prefer the most action-packed shot that starts on a
                // scene cut and lasts long enough to show something (not a 3-frame flash).
                double latest = Math.Min(be + length * 0.5, winEnd);
                Func<double, double> shotScore = c =>
                    0.4 * Math.Min(1.0, shotLength(c) / length) + 0.6 * Math.Min(1.0, a.MotionBetween(c, c + length))
                    - (a.IsDark(c, c + length) ? 0.8 : 0.0);
                var candidates = a.Cuts
                    .Where(c => c >= earliest && c + length <= latest)
                    .Where(c => !hitsBlack(c, c + length))
                    .OrderByDescending(c => shotScore(c))
                    .ThenBy(c => Math.Abs(c - (bs + bin / 2)))
                    .ToList();

                double start;
                if (candidates.Count > 0)
                {
                    start = candidates[0] + 0.08; // skip the transition frame itself
                }
                else if (a.Motion.Count > 0 && earliest + length <= latest)
                {
                    // No usable cut (one long take): take the liveliest stretch of this part.
                    var best = a.Motion
                        .Where(mo => mo.Key >= earliest && mo.Key + length <= latest && !hitsBlack(mo.Key, mo.Key + length))
                        .OrderByDescending(mo => a.MotionBetween(mo.Key, mo.Key + length) - (a.IsDark(mo.Key, mo.Key + length) ? 0.8 : 0.0))
                        .Select(mo => (double?)mo.Key)
                        .FirstOrDefault();
                    if (best == null) continue;
                    start = best.Value;
                }
                else
                {
                    start = earliest + Math.Min(0.5, bin * 0.1);
                    if (start + length > winEnd) break;
                    if (hitsBlack(start, start + length))
                    {
                        var black = a.Black.First(b => b.Key < start + length && b.Value > start);
                        start = black.Value + 0.1;
                        if (start + length > Math.Min(be + length * 0.5, winEnd)) continue;
                    }
                }
                result.Add(new Segment { Start = start, End = start + length });
                lastEnd = start + length;
            }
            return result;
        }

        /// <summary>Render the reel. Returns false if anything went wrong.</summary>
        public static bool Render(string ffmpeg, string source, Analysis a, List<Segment> segments, int maxHeight, string output)
        {
            if (segments.Count == 0) return false;
            var f = new StringBuilder();
            for (int i = 0; i < segments.Count; i++)
            {
                f.AppendFormat(inv, "[0:v]trim=start={0:0.###}:end={1:0.###},setpts=PTS-STARTPTS[v{2}];",
                    segments[i].Start, segments[i].End, i);
            }
            for (int i = 0; i < segments.Count; i++) f.AppendFormat("[v{0}]", i);
            f.AppendFormat(inv, "concat=n={0}:v=1:a=0[vc];[vc]scale=-2:'min({1},ih)',fps=30,format=yuv420p[vout]",
                segments.Count, maxHeight);

            double total = segments.Sum(s => s.End - s.Start);
            if (a.HasAudio)
            {
                // A continuous piece of the soundtrack sounds far better than chopped-up audio.
                double audioStart = Math.Max(0, Math.Min(segments[0].Start, a.Duration - total));
                f.AppendFormat(inv,
                    ";[0:a]atrim=start={0:0.###}:duration={1:0.###},asetpts=PTS-STARTPTS," +
                    "afade=t=in:st=0:d=0.4,afade=t=out:st={2:0.###}:d=1.2[aout]",
                    audioStart, total, Math.Max(0, total - 1.2));
            }

            var scriptFile = output + ".filter.txt";
            File.WriteAllText(scriptFile, f.ToString());
            var part = output + ".part.mp4";
            try
            {
                var args = new StringBuilder("-hide_banner -loglevel error -nostdin -y ");
                args.AppendFormat("-i \"{0}\" -filter_complex_script \"{1}\" -map \"[vout]\" ", source, scriptFile);
                if (a.HasAudio) args.Append("-map \"[aout]\" -c:a aac -b:a 128k ");
                else args.Append("-an ");
                args.Append("-c:v libx264 -preset veryfast -crf 22 -g 60 -movflags +faststart -f mp4 ");
                args.AppendFormat("\"{0}\"", part);

                string so, se;
                if (!VideoService.RunProcess(ffmpeg, args.ToString(), 300, out so, out se)) return false;
                if (!File.Exists(part) || new FileInfo(part).Length < 50 * 1024) return false;
                if (File.Exists(output)) File.Delete(output);
                File.Move(part, output);
                return true;
            }
            finally
            {
                try { File.Delete(scriptFile); } catch { }
                try { if (File.Exists(part)) File.Delete(part); } catch { }
            }
        }

        /// <summary>Analyze + pick + render in one go.</summary>
        public static bool Build(string ffmpeg, string source, int sceneCount, double sceneSeconds, int maxHeight, string output)
        {
            var a = Analyze(ffmpeg, source);
            if (a == null)
            {
                logger.Warn("Highlight reel: couldn't analyze " + source);
                return false;
            }
            var segments = PickSegments(a, sceneCount, sceneSeconds);
            if (segments.Count < 2)
            {
                logger.Info("Highlight reel: video too short for a reel (" + a.Duration.ToString("0.0", inv) + " s)");
                return false;
            }
            return Render(ffmpeg, source, a, segments, maxHeight, output);
        }
    }
}
