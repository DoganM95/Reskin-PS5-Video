using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace ReskinVideoPreviews
{
    public class PlatformInfo
    {
        public string Spec;
        public string Name;
    }

    /// <summary>
    /// Picks the YouTube video that really shows the game. The title has to name the game, and for
    /// console and emulated games the platform matters: "Super Farm" on PS2 is not a modern farming sim.
    /// </summary>
    internal static class YouTubeMatch
    {
        internal class Candidate
        {
            public string Id;
            public double Duration;
            public string Title;
            public bool Live;
            public int Rank;
            public int Score;
            public string Why;
        }

        // ------------------------------------------------------------------ platforms

        private static readonly Dictionary<string, string> specTags = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "sony_playstation", "PS1" }, { "sony_playstation2", "PS2" }, { "sony_playstation3", "PS3" },
            { "sony_playstation4", "PS4" }, { "sony_playstation5", "PS5" }, { "sony_psp", "PSP" }, { "sony_vita", "PS Vita" },
            { "xbox", "Xbox" }, { "xbox360", "Xbox 360" }, { "xbox_one", "Xbox One" }, { "xbox_series", "Xbox Series" },
            { "nintendo_nes", "NES" }, { "nintendo_famicom_disk", "Famicom Disk System" }, { "nintendo_super_nes", "SNES" },
            { "nintendo_64", "N64" }, { "nintendo_gamecube", "GameCube" }, { "nintendo_wii", "Wii" }, { "nintendo_wiiu", "Wii U" },
            { "nintendo_switch", "Switch" }, { "nintendo_switch2", "Switch 2" }, { "nintendo_gameboy", "Game Boy" },
            { "nintendo_gameboycolor", "Game Boy Color" }, { "nintendo_gameboyadvance", "GBA" }, { "nintendo_ds", "Nintendo DS" },
            { "nintendo_3ds", "3DS" }, { "nintendo_virtualboy", "Virtual Boy" },
            { "sega_genesis", "Genesis" }, { "sega_mastersystem", "Master System" }, { "sega_gamegear", "Game Gear" },
            { "sega_cd", "Sega CD" }, { "sega_32x", "32X" }, { "sega_saturn", "Saturn" }, { "sega_dreamcast", "Dreamcast" },
            { "pc_dos", "DOS" }, { "commodore_amiga", "Amiga" }, { "commodore_amiga_cd32", "CD32" }, { "commodore_64", "C64" },
            { "atari_2600", "Atari 2600" }, { "atari_5200", "Atari 5200" }, { "atari_7800", "Atari 7800" },
            { "atari_jaguar", "Jaguar" }, { "atari_lynx", "Lynx" }, { "nec_turbografx_16", "TurboGrafx-16" },
            { "nec_turbografx_cd", "TurboGrafx-CD" }, { "snk_neogeo_cd", "Neo Geo CD" }, { "3do", "3DO" },
            { "adobe_flash", "Flash" }, { "sinclair_zxspectrum", "ZX Spectrum" }, { "amstrad_cpc", "Amstrad CPC" }
        };

        // Platforms Playnite has no specification for, by lower-case name. "" = not a platform to search for.
        private static readonly Dictionary<string, string> nameTags = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "sony psp", "PSP" }, { "super nintendo entertainment system", "SNES" }, { "snk neo geo", "Neo Geo" },
            { "ibm pc", "DOS" }, { "mame 2003 plus", "Arcade" }, { "sega naomi", "Arcade" }, { "sega model 2", "Arcade" },
            { "sega st v", "Arcade" }, { "sega hikaru", "Arcade" }, { "sammy atomiswave", "Arcade" }, { "cave cv1000", "Arcade" },
            { "gaelco", "Arcade" }, { "daphne", "Arcade" }, { "capcom cp system i", "Arcade" }, { "capcom cp system ii", "Arcade" },
            { "capcom cp system iii", "Arcade" }, { "various", "" }, { "rpg maker", "" }, { "microsoft x cloud", "" }
        };

        // Current platforms: their games are usually on Steam too and have real trailers.
        private static readonly HashSet<string> modernTags = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "PS4", "PS5", "Xbox One", "Xbox Series", "Switch", "Switch 2"
        };

        // Extra words that show a video is from the right platform (emulators, long names).
        private static readonly Dictionary<string, string[]> tagAliases = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            { "PS1", new[] { "psx", "psone", "playstation", "playstation1", "duckstation", "epsxe" } },
            { "PS2", new[] { "playstation2", "pcsx2" } },
            { "PS3", new[] { "playstation3", "rpcs3" } },
            { "PSP", new[] { "ppsspp", "playstationportable" } },
            { "PS Vita", new[] { "vita", "vita3k" } },
            { "Xbox", new[] { "xemu", "originalxbox" } },
            { "Xbox 360", new[] { "x360", "xenia" } },
            { "GameCube", new[] { "gc", "ngc", "dolphin", "nintendogamecube" } },
            { "Wii", new[] { "dolphin", "nintendowii" } },
            { "Wii U", new[] { "cemu" } },
            { "N64", new[] { "nintendo64", "project64" } },
            { "SNES", new[] { "supernintendo", "superfamicom", "sfc", "snes9x" } },
            { "NES", new[] { "famicom", "nintendoentertainmentsystem" } },
            { "GBA", new[] { "gameboyadvance", "mgba" } },
            { "Nintendo DS", new[] { "nds", "ds", "melonds", "desmume" } },
            { "3DS", new[] { "nintendo3ds", "citra" } },
            { "Genesis", new[] { "megadrive", "segagenesis" } },
            { "Dreamcast", new[] { "dc", "flycast" } },
            { "Switch", new[] { "nintendoswitch", "yuzu", "ryujinx" } },
            { "DOS", new[] { "msdos", "dosbox" } },
            { "Arcade", new[] { "mame", "arcade" } }
        };

        // Other platforms; a retro game's video that names one of these is probably a remake or port.
        private static readonly string[] otherPlatformKeys =
        {
            "ps1", "ps2", "ps3", "ps4", "ps5", "psp", "psvita", "playstation2", "playstation3", "playstation4", "playstation5",
            "xbox", "xbox360", "xboxone", "xboxseries", "xboxseriesx", "gamecube", "wii", "wiiu", "switch", "nintendoswitch",
            "n64", "snes", "nes", "gba", "nds", "3ds", "dreamcast", "saturn", "genesis", "megadrive", "pc", "steam",
            "android", "ios", "iphone", "mobile"
        };

        internal static string PlatformTag(GameInfo game)
        {
            if (game == null || game.Platforms == null || game.Platforms.Count == 0) return null;
            string tag = null;
            foreach (var p in game.Platforms)
            {
                if (p == null) continue;
                if (IsPc(p)) return null; // any PC version: search like a PC game
                var t = Tag(p);
                if (tag == null && !string.IsNullOrEmpty(t)) tag = t;
            }
            return tag;
        }

        /// <summary>Older console / emulated platform: Steam name matches and "official trailers" are unreliable.</summary>
        internal static bool IsRetro(string tag)
        {
            return !string.IsNullOrEmpty(tag) && !modernTags.Contains(tag);
        }

        private static bool IsPc(PlatformInfo p)
        {
            var spec = p.Spec ?? string.Empty;
            if (spec.Equals("pc_windows", StringComparison.OrdinalIgnoreCase) || spec.Equals("pc_linux", StringComparison.OrdinalIgnoreCase)
                || spec.Equals("macintosh", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            return string.IsNullOrEmpty(spec) && Regex.IsMatch(p.Name ?? string.Empty, @"\b(windows|linux|macos|mac os)\b", RegexOptions.IgnoreCase);
        }

        private static string Tag(PlatformInfo p)
        {
            string tag;
            if (!string.IsNullOrEmpty(p.Spec) && specTags.TryGetValue(p.Spec, out tag)) return tag;
            var name = (p.Name ?? string.Empty).Trim();
            if (name.Length == 0) return null;
            if (nameTags.TryGetValue(name, out tag)) return tag;
            return Regex.Replace(name, @"^(Sony|Microsoft)\s+", "", RegexOptions.IgnoreCase);
        }

        private static IEnumerable<string> PlatformKeys(string tag)
        {
            yield return Key(tag);
            string[] aliases;
            if (tagAliases.TryGetValue(tag, out aliases))
            {
                foreach (var a in aliases) yield return a;
            }
        }

        // ------------------------------------------------------------------ names

        /// <summary>"Incredible Hulk, The - Ultimate Destruction (USA)" -> "The Incredible Hulk - Ultimate Destruction".</summary>
        internal static string CleanName(string name)
        {
            var s = Regex.Replace(name ?? string.Empty, "[\"™®©]", "");
            s = Regex.Replace(s, @"\(.*?\)|\[.*?\]", " ");
            // Scene release names: "Gripshift EU UMD PSP-WAR3X", "Daxter US PSN PSP-HR".
            // Region words are only removed together with the release tag ("Among Us" stays as it is).
            var scene = Regex.Match(s, @"[\s_.]+(PSP|PS2|PS3|NDS|3DS|WII|WIIU|NGC|GC|XBOX|X360|NSW|DC)-[A-Za-z0-9]+\s*$", RegexOptions.IgnoreCase);
            if (scene.Success)
            {
                s = s.Substring(0, scene.Index);
                s = Regex.Replace(s, @"([\s_.]+(EU|EUR|US|USA|UK|AS|ASIA|JP|JPN|KR|PAL|NTSC|NTSC-U|NTSC-J|UMD|PSN|ISO|CSO|MULTI\d*|REPACK|PROPER|RIP))+\s*$", "", RegexOptions.IgnoreCase);
            }
            s = Regex.Replace(s, @"^(.+?),\s*(The|A|An)\b(.*)$", "$2 $1$3", RegexOptions.IgnoreCase);
            return Regex.Replace(s, @"\s+", " ").Trim();
        }

        /// <summary>Search queries in order; the second is only used if the first finds nothing that fits.</summary>
        internal static List<string> Queries(string name, string tag)
        {
            var q = Regex.Replace(CleanName(name), @"\s+[-–—:]\s+|:\s+|\s+/\s+", " ");
            q = Regex.Replace(q, @"\s+", " ").Trim();
            if (IsRetro(tag)) return new List<string> { q + " " + tag + " gameplay", q + " gameplay" };
            return new List<string> { q + " official gameplay trailer", q + " gameplay" };
        }

        /// <summary>Lower-case words, accents removed, roman numerals as digits ("ii" -> "2").</summary>
        internal static List<string> Tokens(string text)
        {
            return Regex.Matches(Prepare(text), @"[\p{L}\p{N}]+").Cast<Match>().Select(m => Roman(m.Value)).ToList();
        }

        /// <summary>For each title word: is it the start of a subtitle ("Black Mirror: Thronglets")?</summary>
        private static List<bool> ColonBefore(string text)
        {
            var s = Prepare(text);
            var list = new List<bool>();
            int last = 0;
            foreach (Match m in Regex.Matches(s, @"[\p{L}\p{N}]+"))
            {
                list.Add(s.IndexOf(':', last, m.Index - last) >= 0);
                last = m.Index + m.Length;
            }
            return list;
        }

        private static string Prepare(string text)
        {
            var folded = (text ?? string.Empty).Normalize(NormalizationForm.FormD);
            var sb = new StringBuilder(folded.Length);
            foreach (var c in folded)
            {
                if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) sb.Append(c);
            }
            var s = sb.ToString().ToLowerInvariant().Replace("&", " and ");
            return Regex.Replace(s, @"['’`]", "");
        }

        private static string Roman(string t)
        {
            switch (t)
            {
                case "ii": return "2";
                case "iii": return "3";
                case "iv": return "4";
                case "vi": return "6";
                case "vii": return "7";
                case "viii": return "8";
                case "ix": return "9";
                default: return t;
            }
        }

        private static string Key(string text)
        {
            return string.Concat(Tokens(text));
        }

        /// <summary>True if consecutive title words spell <paramref name="key"/> ("dragonball" = "Dragon Ball").</summary>
        internal static bool ContainsRun(List<string> tokens, string key)
        {
            return RunEnd(tokens, key) >= 0;
        }

        /// <summary>Index of the last title word of the first run that spells <paramref name="key"/>, or -1.</summary>
        private static int RunEnd(List<string> tokens, string key)
        {
            if (string.IsNullOrEmpty(key)) return -1;
            for (int i = 0; i < tokens.Count; i++)
            {
                if (!key.StartsWith(tokens[i], StringComparison.Ordinal)) continue;
                int len = 0;
                for (int j = i; j < tokens.Count; j++)
                {
                    var t = tokens[j];
                    if (len + t.Length > key.Length || string.CompareOrdinal(key, len, t, 0, t.Length) != 0) break;
                    len += t.Length;
                    if (len == key.Length) return j;
                }
            }
            return -1;
        }

        private static readonly HashSet<string> stopWords = new HashSet<string> { "the", "a", "an", "of", "and", "in", "on", "to", "for", "at" };

        private class NameResult
        {
            public bool Full;        // the whole name appears in the title
            public double Ratio;     // otherwise: share of the name's words in the title (0 = no)
            public int Words;
            public int End = -1;     // full match: index of its last title word
        }

        private static NameResult NameMatch(List<string> tokens, string gameName)
        {
            var result = new NameResult();
            var alternatives = CleanName(gameName).Split(new[] { " / " }, StringSplitOptions.RemoveEmptyEntries);
            foreach (var alt in alternatives)
            {
                var words = Tokens(alt);
                var keys = new List<string> { string.Concat(words), Key(StripEdition(alt)) };
                if (words.Count > 1 && words[0] == "the") keys.Add(string.Concat(words.Skip(1)));
                foreach (var k in keys)
                {
                    if (k.Length < 3) continue;
                    int end = RunEnd(tokens, k);
                    if (end >= 0) { result.Full = true; result.End = end; return result; }
                }

                var significant = words.Where(w => !stopWords.Contains(w) && (w.Length > 1 || char.IsDigit(w[0]))).Distinct().ToList();
                if (significant.Count < 2 || !ContainsRun(tokens, significant[0])) continue;
                // A sequel number has to match: "Budokai 2" is not "Budokai 3".
                if (significant.Any(w => char.IsDigit(w[0]) && !ContainsRun(tokens, w))) continue;
                double ratio = (double)significant.Count(w => ContainsRun(tokens, w)) / significant.Count;
                if (ratio > result.Ratio) { result.Ratio = ratio; result.Words = significant.Count; }
            }
            return result;
        }

        // Words that may follow the game's name without it being a different game ("Doom - PS1 Gameplay").
        private static readonly HashSet<string> afterNameWords = new HashSet<string>
        {
            "gameplay", "trailer", "official", "hd", "4k", "1080p", "720p", "60fps", "launch", "reveal", "teaser", "full",
            "part", "episode", "ep", "intro", "opening", "ending", "longplay", "walkthrough", "playthrough", "lets", "demo",
            "game", "video", "videogame", "all", "first", "level", "stage", "mission", "chapter", "pal", "ntsc", "usa",
            "europe", "japan", "version", "playstation", "nintendo", "sega", "microsoft", "sony", "emulator", "no",
            "gamecube", "gc", "ngc", "pc", "ps"
        };

        internal static string StripEdition(string name)
        {
            if (string.IsNullOrEmpty(name)) return string.Empty;
            var s = Regex.Replace(name, @"\(.*?\)|\[.*?\]", " ");
            s = Regex.Replace(s,
                @"[-:–—]?\s*(the\s+)?(goty|game of the year|definitive|complete|deluxe|ultimate|enhanced|remastered|gold|special|anniversary|digital deluxe|standard|premium|director'?s cut)(\s+(edition|version))?\s*$",
                "", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"\s+edition\s*$", "", RegexOptions.IgnoreCase);
            return s.Trim();
        }

        // ------------------------------------------------------------------ scoring

        // Not gameplay of the game itself.
        private static readonly string[] rejectWords =
        {
            "react", "reaction", "reacts", "review", "tier list", "ranking", "ranked", "comparison", "compared", "podcast",
            "explained", "first impression", "unboxing", "tutorial", "how to", "guide", "tips", "glitch", "mod", "mods",
            "modded", "cheat", "cheats", "ost", "soundtrack", "music", "theme song", "remix", "cover", "piano", "cutscenes",
            "all cutscenes", "the movie", "game movie", "lore", "fan made", "fanmade", "fan game", "minecraft", "roblox",
            "fortnite", "shorts", "vertical", "tas", "iceberg", "retrospective", "documentary", "analysis", "interview",
            "commentary by", "speedrun explained", "trailer reaction", "rant", "worst", "best games", "games like",
            // TV shows and films with the same name
            "netflix", "paramount", "hbo", "hulu", "disney", "prime video", "tv series", "tv show", "season", "film",
            "movie", "series trailer", "official teaser trailer", "cast", "netflix series"
        };

        /// <summary>A pick at least this good ends the search; weaker ones also try the next query.</summary>
        internal const int GoodScore = 100;

        // Gameplay, but not the best source: long, partial or someone playing live.
        private static readonly string[] longPlayWords =
        {
            "walkthrough", "playthrough", "longplay", "full game", "lets play", "let s play", "part", "episode", "ep", "100"
        };

        internal static Candidate Pick(IEnumerable<Candidate> candidates, string gameName, string tag)
        {
            bool retro = IsRetro(tag);
            var nameTokens = new HashSet<string>(Tokens(CleanName(gameName)));
            var nameText = " " + string.Join(" ", nameTokens) + " ";
            var ownPlatform = tag == null ? new string[0] : PlatformKeys(tag).ToArray();

            Candidate best = null;
            foreach (var c in candidates)
            {
                if (c == null || string.IsNullOrEmpty(c.Id) || string.IsNullOrEmpty(c.Title) || c.Live) continue;
                if (c.Duration > 0 && c.Duration < 20) continue;
                var tokens = Tokens(c.Title);
                var name = NameMatch(tokens, gameName);
                bool onPlatform = ownPlatform.Any(k => ContainsRun(tokens, k));
                // Most of the words is enough when the video is clearly from the right platform
                // ("Def Jam: Fight for NY (PS2)" for "Def Jam - Fight for New York").
                bool partial = name.Ratio >= 0.75 || (retro && onPlatform && name.Words >= 3 && name.Ratio >= 0.6);
                if (!name.Full && !partial) continue;

                var text = " " + string.Join(" ", tokens) + " ";
                var why = new List<string>();
                int score = 30 - c.Rank * 3;
                score += name.Full ? 40 : 15;
                why.Add(name.Full ? "name" : "most of the name");

                if (name.Full && name.End + 1 < tokens.Count)
                {
                    var next = tokens[name.End + 1];
                    int number;
                    if (int.TryParse(next, out number) && number >= 1 && number <= 20)
                    {
                        // "Black Mirror 2" is the sequel of "Black Mirror".
                        score -= 40;
                        why.Add("sequel " + next);
                    }
                    else if (ColonBefore(c.Title)[name.End + 1] && !afterNameWords.Contains(next)
                        && !ownPlatform.Contains(next) && !otherPlatformKeys.Contains(next))
                    {
                        // "Black Mirror: Thronglets" is another game than "Black Mirror".
                        score -= 30;
                        why.Add("subtitle '" + next + "'");
                    }
                }

                bool rejected = false;
                foreach (var w in rejectWords)
                {
                    if (text.Contains(" " + w + " ") && !nameText.Contains(" " + w + " ")) { rejected = true; why.Add("not gameplay: " + w); break; }
                }
                if (rejected) continue;

                foreach (var w in longPlayWords)
                {
                    if (text.Contains(" " + w + " ") && !nameText.Contains(" " + w + " "))
                    {
                        // Only the start of long videos is downloaded, and a full playthrough
                        // starts with menus and cutscenes.
                        score += retro ? -20 : -40;
                        why.Add(w);
                        break;
                    }
                }
                if (Regex.IsMatch(text, @" (live|livestream|stream|streaming|vod) ")) { score -= 40; why.Add("stream"); }
                if (Regex.IsMatch(text, @" speedrun ")) { score -= 20; why.Add("speedrun"); }
                if (Regex.IsMatch(text, @" (beta|prototype|demo) ") && !Regex.IsMatch(nameText, @" (beta|prototype|demo) ")) { score -= 10; why.Add("demo"); }
                if (Regex.IsMatch(text, @" (intro|opening) ")) score -= 10;
                if (retro && Regex.IsMatch(text, @" (remake|remaster|remastered|reboot) ") && !Regex.IsMatch(nameText, @" (remake|remaster|remastered|reboot) "))
                {
                    score -= 25;
                    why.Add("remake");
                }

                if (text.Contains(" gameplay ")) { score += 25; why.Add("gameplay"); }
                if (text.Contains(" trailer ")) score += retro ? 5 : 25;
                if (!retro && text.Contains(" official ")) score += 10;
                if (tag == null && Regex.IsMatch(text, @" (pc|steam|game) ")) score += 10;
                if (Regex.IsMatch(text, @" (hd|1080p|720p|4k|60fps|no commentary) ")) score += 5;

                if (onPlatform) { score += 25; why.Add(tag); }
                else if (retro)
                {
                    // Videos of older games nearly always say the platform; one that doesn't is
                    // often something else with the same name.
                    score -= 35;
                    why.Add("no platform");
                    if (otherPlatformKeys.Any(k => !ownPlatform.Contains(k) && !nameTokens.Contains(k) && ContainsRun(tokens, k)))
                    {
                        score -= 25;
                        why.Add("other platform");
                    }
                }

                if (c.Duration <= 0) score -= 60;
                else if (retro) score += c.Duration > 3600 ? -15 : c.Duration > 2400 ? 0 : 10;
                else if (c.Duration <= 720) score += 10;
                else score -= c.Duration > 1800 ? 80 : 30;

                c.Score = score;
                c.Why = string.Join(", ", why);
                if (score >= 40 && (best == null || score > best.Score)) best = c;
            }
            return best;
        }

        /// <summary>Parses "id|duration|live_status|title" lines printed by yt-dlp.</summary>
        internal static List<Candidate> ParseSearch(string stdout)
        {
            var list = new List<Candidate>();
            if (string.IsNullOrEmpty(stdout)) return list;
            foreach (var raw in stdout.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = raw.Split(new[] { '|' }, 4);
                if (parts.Length < 4 || !Regex.IsMatch(parts[0], @"^[\w-]{6,20}$")) continue;
                double duration;
                double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out duration);
                list.Add(new Candidate
                {
                    Id = parts[0],
                    Duration = duration,
                    Live = parts[2] == "is_live" || parts[2] == "is_upcoming",
                    Title = parts[3].Trim(),
                    Rank = list.Count
                });
            }
            return list;
        }
    }
}
