using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Playnite.SDK;
using Playnite.SDK.Data;
using Playnite.SDK.Models;

namespace ReskinVideoPreviews
{
    /// <summary>Thread-safe snapshot of the game fields the fetchers need.</summary>
    public class GameInfo
    {
        public Guid Id;
        public string Name;
        public Guid PluginId;
        public string GameId;
        public List<string> LinkUrls;
        public List<PlatformInfo> Platforms;

        public static GameInfo FromGame(Game game)
        {
            var info = new GameInfo
            {
                Id = game.Id,
                Name = game.Name,
                PluginId = game.PluginId,
                GameId = game.GameId,
                LinkUrls = new List<string>(),
                Platforms = new List<PlatformInfo>()
            };
            if (game.Links != null)
            {
                foreach (var link in game.Links)
                {
                    if (link != null && !string.IsNullOrEmpty(link.Url)) info.LinkUrls.Add(link.Url);
                }
            }
            try
            {
                if (game.Platforms != null)
                {
                    foreach (var p in game.Platforms)
                    {
                        if (p != null) info.Platforms.Add(new PlatformInfo { Spec = p.SpecificationId, Name = p.Name });
                    }
                }
            }
            catch { } // database not available: treated like a PC game
            return info;
        }
    }

    public class VideoService
    {
        private static readonly ILogger logger = LogManager.GetLogger();
        private const string EmlPluginDataId = "705fdbca-e1fc-4004-b839-1d040b8b4429";
        private const int MaxPendingHighPriority = 24;
        private static readonly TimeSpan MissingRetryAfter = TimeSpan.FromDays(14);

        private readonly IPlayniteAPI api;
        private readonly Func<VideoPreviewSettings> getSettings;
        private readonly string dataDir;
        private readonly Guid steamPluginId = BuiltinExtensions.GetIdFromExtension(BuiltinExtension.SteamLibrary);

        private readonly object sync = new object();
        private const int MaxPendingVisible = 300;
        private readonly LinkedList<FetchJob>[] queues = { new LinkedList<FetchJob>(), new LinkedList<FetchJob>(), new LinkedList<FetchJob>() };
        private volatile bool notifyBackgroundDone;
        private readonly Dictionary<Guid, FetchJob> pending = new Dictionary<Guid, FetchJob>();
        private readonly SemaphoreSlim signal = new SemaphoreSlim(0);
        private readonly CancellationTokenSource shutdown = new CancellationTokenSource();
        private readonly Dictionary<string, int> steamIdCache = new Dictionary<string, int>();

        private Dictionary<Guid, DateTime> missing = new Dictionary<Guid, DateTime>();
        private readonly HashSet<Guid> failedThisSession = new HashSet<Guid>();
        // Games whose yt-dlp run errored (tool broken/outdated, YouTube blocking): skipped for this
        // session only, so they're retried after a restart instead of being marked as "no video".
        private readonly HashSet<Guid> youTubeErrorThisSession = new HashSet<Guid>();

        private int backgroundQueued, backgroundDone, backgroundFound;

        private class FetchJob
        {
            public GameInfo Game;
            public int Priority;
            public bool Running;
            public bool IgnoreMissing;
            public bool Persistent;
            public TaskCompletionSource<string> Tcs = new TaskCompletionSource<string>();
        }

        public VideoService(IPlayniteAPI api, string dataDir, Func<VideoPreviewSettings> getSettings)
        {
            this.api = api;
            this.dataDir = dataDir;
            this.getSettings = getSettings;
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            LoadMissing();
            CleanupPartialFiles();

            // Worker 0 is the fast lane for the focused game; 1..ParallelBuilds build everything else.
            // All are created up front; workers above the configured count just idle.
            for (int i = 0; i <= MaxParallelBuilds; i++)
            {
                int index = i;
                Task.Factory.StartNew(() => WorkerLoop(index), TaskCreationOptions.LongRunning);
            }
        }

        private VideoPreviewSettings Settings { get { return getSettings(); } }

        // ------------------------------------------------------------------ paths

        public string PersistentDir
        {
            get
            {
                var custom = Settings.CacheFolder;
                return string.IsNullOrWhiteSpace(custom) ? Path.Combine(dataDir, "Videos") : custom;
            }
        }

        public string TempDir
        {
            get { return Path.Combine(Path.GetTempPath(), "PlayniteVideoPreviews"); }
        }

        private string EmlGameDir(Guid gameId)
        {
            return Path.Combine(api.Paths.ConfigurationPath, "ExtraMetadata", "games", gameId.ToString());
        }

        /// <summary>File name of our own preview; depends on the style so switching styles re-generates.</summary>
        private string OwnFileName(Guid gameId)
        {
            return gameId + (Settings.PreviewStyle == PreviewStyle.HighlightReel ? ".reel.mp4" : ".clip.mp4");
        }

        // Every visible tile asks "is there a video?" whenever playback state changes. Answer that from
        // memory: one directory scan builds the index, builds/deletes keep it current.
        private readonly object indexLock = new object();
        private Dictionary<string, string> ownIndex;   // file name -> full path
        private string ownIndexKey;
        private readonly Dictionary<Guid, string> emlIndex = new Dictionary<Guid, string>(); // null = none

        private Dictionary<string, string> OwnIndex
        {
            get
            {
                var key = PersistentDir + "|" + TempDir;
                lock (indexLock)
                {
                    if (ownIndex != null && ownIndexKey == key) return ownIndex;
                    var index = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    // Temp first so a persistent copy of the same file wins.
                    foreach (var dir in new[] { TempDir, PersistentDir })
                    {
                        try
                        {
                            if (!Directory.Exists(dir)) continue;
                            foreach (var f in Directory.EnumerateFiles(dir, "*.mp4"))
                            {
                                var name = Path.GetFileName(f);
                                if (name.EndsWith(".reel.mp4", StringComparison.OrdinalIgnoreCase) ||
                                    name.EndsWith(".clip.mp4", StringComparison.OrdinalIgnoreCase))
                                {
                                    index[name] = f;
                                }
                            }
                        }
                        catch (Exception e) { logger.Warn(e, "Couldn't index " + dir); }
                    }
                    ownIndex = index;
                    ownIndexKey = key;
                    return ownIndex;
                }
            }
        }

        private void IndexOwnFile(string path)
        {
            lock (indexLock) { OwnIndex[Path.GetFileName(path)] = path; }
        }

        /// <summary>Forget cached file lookups (after deletes, settings or library changes).</summary>
        public void InvalidateIndex()
        {
            lock (indexLock)
            {
                ownIndex = null;
                emlIndex.Clear();
            }
        }

        /// <summary>Number of games with a preview in the current style.</summary>
        public int CountOwnVideos()
        {
            var suffix = Settings.PreviewStyle == PreviewStyle.HighlightReel ? ".reel.mp4" : ".clip.mp4";
            lock (indexLock) { return OwnIndex.Keys.Count(k => k.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)); }
        }

        public int QueuedCount { get { lock (sync) { return queues.Sum(q => q.Count); } } }

        public int RunningCount { get { lock (sync) { return pending.Values.Count(j => j.Running); } } }

        // Previews that couldn't be deleted by RematchRetroGames (in use): ignored until rebuilt.
        private readonly HashSet<Guid> stale = new HashSet<Guid>();

        /// <summary>
        /// One-time: previews of console and emulated games built before the lookup knew about
        /// platforms are often of a different game with the same name. Delete them so they get
        /// rebuilt, and retry the games that were marked as having no video.
        /// </summary>
        public void RematchRetroGames(IEnumerable<Game> games)
        {
            var marker = Path.Combine(dataDir, "rematch-retro-1.done");
            if (File.Exists(marker)) return;
            int count = 0;
            foreach (var game in games)
            {
                if (!YouTubeMatch.IsRetro(YouTubeMatch.PlatformTag(GameInfo.FromGame(game)))) continue;
                bool had = false;
                foreach (var dir in new[] { PersistentDir, TempDir })
                {
                    foreach (var suffix in new[] { ".reel.mp4", ".clip.mp4" })
                    {
                        var file = Path.Combine(dir, game.Id + suffix);
                        if (!File.Exists(file)) continue;
                        had = true;
                        if (!TryDelete(file)) lock (indexLock) { stale.Add(game.Id); }
                    }
                }
                lock (sync) { had |= missing.Remove(game.Id); }
                if (had) count++;
            }
            SaveMissing();
            InvalidateIndex();
            try
            {
                Directory.CreateDirectory(dataDir);
                File.WriteAllText(marker, DateTime.UtcNow.ToString("o"));
            }
            catch (Exception e) { logger.Warn(e, "Couldn't write " + marker); }
            logger.Info("Rebuilding previews of " + count + " console/emulated games with platform-aware matching.");
        }

        /// <summary>Preview generated by this extension (highlight reel / clip), or null.</summary>
        public string FindOwnVideo(Guid gameId)
        {
            lock (indexLock)
            {
                if (stale.Count > 0 && stale.Contains(gameId)) return null;
                string path;
                return OwnIndex.TryGetValue(OwnFileName(gameId), out path) ? path : null;
            }
        }

        /// <summary>Video downloaded by Extra Metadata Loader, or null.</summary>
        public string FindEmlVideo(Guid gameId)
        {
            var s = Settings;
            if (!s.UseExtraMetadataVideos) return null;
            lock (failedThisSession) { if (failedThisSession.Contains(gameId)) return null; }
            lock (indexLock)
            {
                string cached;
                if (emlIndex.TryGetValue(gameId, out cached)) return cached;
            }
            var dir = EmlGameDir(gameId);
            var micro = Path.Combine(dir, "VideoMicrotrailer.mp4");
            var trailer = Path.Combine(dir, "VideoTrailer.mp4");
            var first = s.PreferMicrotrailer ? micro : trailer;
            var second = s.PreferMicrotrailer ? trailer : micro;
            string found = File.Exists(first) ? first : File.Exists(second) ? second : null;
            lock (indexLock) { emlIndex[gameId] = found; }
            return found;
        }

        /// <summary>Full EML trailer, usable as an offline source for a highlight reel.</summary>
        private string FindEmlTrailer(Guid gameId)
        {
            var path = Path.Combine(EmlGameDir(gameId), "VideoTrailer.mp4");
            return File.Exists(path) ? path : null;
        }

        /// <summary>
        /// Best playable local file: our own highlight reel first (it shows the best moments), then
        /// Extra Metadata Loader's videos. Cheap, safe on the UI thread.
        /// </summary>
        public string FindLocalVideo(Guid gameId)
        {
            return FindOwnVideo(gameId) ?? FindEmlVideo(gameId);
        }

        public bool IsOwnCacheFile(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            var full = Path.GetFullPath(path);
            return full.StartsWith(Path.GetFullPath(PersistentDir), StringComparison.OrdinalIgnoreCase)
                || full.StartsWith(Path.GetFullPath(TempDir), StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Called when a file couldn't be played. Our own broken files are deleted.</summary>
        public void ReportPlaybackFailure(Guid gameId, string path)
        {
            logger.Warn("Video preview failed to play: " + path);
            if (IsOwnCacheFile(path))
            {
                TryDelete(path);
                InvalidateIndex();
            }
            else
            {
                // Don't keep retrying a file we don't own (e.g. an EML AV1 file) this session.
                lock (failedThisSession) { failedThisSession.Add(gameId); }
            }
        }

        public bool IsKnownMissing(Guid gameId)
        {
            lock (sync)
            {
                DateTime when;
                return missing.TryGetValue(gameId, out when) && DateTime.UtcNow - when < MissingRetryAfter;
            }
        }

        public bool DeleteCachedVideo(Guid gameId)
        {
            bool any = false;
            foreach (var suffix in new[] { ".reel.mp4", ".clip.mp4", ".mp4" })
            {
                any |= TryDelete(Path.Combine(PersistentDir, gameId + suffix));
                any |= TryDelete(Path.Combine(TempDir, gameId + suffix));
            }
            lock (sync) { missing.Remove(gameId); }
            SaveMissing();
            InvalidateIndex();
            return any;
        }

        public void ClearCache()
        {
            foreach (var dir in new[] { PersistentDir, TempDir })
            {
                try
                {
                    if (!Directory.Exists(dir)) continue;
                    foreach (var file in Directory.GetFiles(dir, "*.mp4")) TryDelete(file);
                }
                catch (Exception e) { logger.Error(e, "Failed to clear " + dir); }
            }
            lock (sync) { missing.Clear(); }
            SaveMissing();
            InvalidateIndex();
        }

        /// <summary>Removes half-written downloads left behind if Playnite closed mid-download.</summary>
        private void CleanupPartialFiles()
        {
            try
            {
                var dir = PersistentDir;
                if (!Directory.Exists(dir)) return;
                foreach (var f in Directory.GetFiles(dir, "*.part.mp4")) TryDelete(f);
                foreach (var f in Directory.GetFiles(dir, "*.mp4.yt*")) TryDelete(f);
                foreach (var f in Directory.GetFiles(dir, "*.src.mkv")) TryDelete(f);
                foreach (var f in Directory.GetFiles(dir, "*.filter.txt")) TryDelete(f);
                // v1.0 cache files ("<guid>.mp4": plain 30 s clips of whatever trailer came first).
                foreach (var f in Directory.GetFiles(dir, "*.mp4"))
                {
                    Guid ignored;
                    if (Guid.TryParse(Path.GetFileNameWithoutExtension(f), out ignored)) TryDelete(f);
                }
            }
            catch (Exception e) { logger.Warn(e, "Failed to clean partial downloads"); }
        }

        public void PurgeTempDir()
        {
            try
            {
                if (Directory.Exists(TempDir)) Directory.Delete(TempDir, true);
            }
            catch (Exception e) { logger.Warn(e, "Failed to purge temp preview folder"); }
        }

        public long GetCacheSizeBytes()
        {
            try
            {
                if (!Directory.Exists(PersistentDir)) return 0;
                return Directory.GetFiles(PersistentDir, "*.mp4").Sum(f => new FileInfo(f).Length);
            }
            catch { return 0; }
        }

        // ------------------------------------------------------------------ queue
        //
        // Three priority tiers, each served newest-first except the library tier:
        //   High    - the tile the user is looking at right now (focused / playing), newest first
        //   Visible - tiles currently on screen, in screen order; tiles that scroll away drop back
        //             to the library tier, so this tier only ever holds what's actually visible
        //   Library - everything else, prebuilt in the background at startup
        // Worker 0 is a fast lane that only takes High jobs, so the focused game never waits behind
        // the backlog. Workers 1..ParallelBuilds take High, then Visible, then Library jobs.

        public const int PriorityHigh = 0, PriorityVisible = 1, PriorityLibrary = 2;
        public const int MaxParallelBuilds = 8;

        /// <summary>Fetch a video for a game the user is looking at right now.</summary>
        public Task<string> RequestAsync(Game game, bool ignoreMissing = false, bool forcePersistent = false)
        {
            return Enqueue(GameInfo.FromGame(game), PriorityHigh, ignoreMissing, forcePersistent || Settings.KeepRetrievedVideos);
        }

        /// <summary>A tile for this game is on screen: build its preview soon, ahead of the library backlog.</summary>
        public void RequestVisible(Game game)
        {
            if (FindOwnVideo(game.Id) != null) return;
            Enqueue(GameInfo.FromGame(game), PriorityVisible, false, Settings.KeepRetrievedVideos);
        }

        /// <summary>Queue library (background/offline) builds, in the given order. Returns how many were queued.</summary>
        public int QueueBackground(IEnumerable<Game> games, bool ignoreMissing, bool notifyWhenDone = true)
        {
            int count = 0;
            foreach (var game in games)
            {
                if (FindOwnVideo(game.Id) != null) continue;
                if (!ignoreMissing && IsKnownMissing(game.Id)) continue;
                lock (sync) { if (pending.ContainsKey(game.Id)) continue; }
                Enqueue(GameInfo.FromGame(game), PriorityLibrary, ignoreMissing, true);
                count++;
            }
            if (count > 0)
            {
                Interlocked.Add(ref backgroundQueued, count);
                if (notifyWhenDone) notifyBackgroundDone = true;
            }
            return count;
        }

        public int PendingBackgroundCount
        {
            get { lock (sync) { return queues[PriorityLibrary].Count; } }
        }

        public void CancelBackground()
        {
            lock (sync)
            {
                foreach (var job in queues[PriorityLibrary])
                {
                    pending.Remove(job.Game.Id);
                    job.Tcs.TrySetResult(null);
                }
                queues[PriorityLibrary].Clear();
            }
            Interlocked.Exchange(ref backgroundQueued, 0);
            Interlocked.Exchange(ref backgroundDone, 0);
            Interlocked.Exchange(ref backgroundFound, 0);
        }

        /// <summary>A tile scrolled out of view: its pending build is no longer more urgent than the library.</summary>
        public void ReleaseVisible(Guid gameId)
        {
            lock (sync)
            {
                FetchJob job;
                if (!pending.TryGetValue(gameId, out job) || job.Running || job.Priority != PriorityVisible) return;
                queues[PriorityVisible].Remove(job);
                job.Priority = PriorityLibrary;
                queues[PriorityLibrary].AddFirst(job);
            }
        }

        private void AddToQueue(FetchJob job)
        {
            var q = queues[job.Priority];
            if (job.Priority != PriorityHigh)
            {
                // Visible: screen order (tiles load top-left first). Library: likely-seen-first order.
                q.AddLast(job);
                if (job.Priority == PriorityVisible && q.Count > MaxPendingVisible)
                {
                    var stale = q.First.Value;
                    q.RemoveFirst();
                    stale.Priority = PriorityLibrary;
                    queues[PriorityLibrary].AddFirst(stale);
                }
                return;
            }
            q.AddFirst(job); // most recently focused first
            int cap = job.Priority == PriorityHigh ? MaxPendingHighPriority : MaxPendingVisible;
            while (q.Count > cap)
            {
                // Scrolled past long ago: high -> visible, visible -> front of the library tier.
                var stale = q.Last.Value;
                q.RemoveLast();
                stale.Priority++;
                if (stale.Priority == PriorityLibrary) queues[PriorityLibrary].AddFirst(stale);
                else queues[stale.Priority].AddLast(stale);
            }
        }

        private Task<string> Enqueue(GameInfo game, int priority, bool ignoreMissing, bool persistent)
        {
            lock (sync)
            {
                FetchJob existing;
                if (pending.TryGetValue(game.Id, out existing))
                {
                    existing.Persistent |= persistent;
                    existing.IgnoreMissing |= ignoreMissing;
                    if (!existing.Running && priority <= existing.Priority)
                    {
                        queues[existing.Priority].Remove(existing);
                        existing.Priority = priority;
                        AddToQueue(existing);
                        signal.Release();
                    }
                    return existing.Tcs.Task;
                }

                var job = new FetchJob { Game = game, Priority = priority, IgnoreMissing = ignoreMissing, Persistent = persistent };
                pending[game.Id] = job;
                AddToQueue(job);
                signal.Release();
                return job.Tcs.Task;
            }
        }

        private FetchJob Take(int workerIndex)
        {
            lock (sync)
            {
                // Worker 0 = fast lane for the focused game; workers beyond the configured count idle.
                int lowest = workerIndex == 0 ? PriorityHigh : PriorityLibrary;
                if (workerIndex > Math.Max(1, Math.Min(MaxParallelBuilds, Settings.ParallelBuilds))) return null;
                for (int p = PriorityHigh; p <= lowest; p++)
                {
                    if (queues[p].Count > 0)
                    {
                        var job = queues[p].First.Value;
                        queues[p].RemoveFirst();
                        job.Running = true;
                        return job;
                    }
                }
                return null;
            }
        }

        private void WorkerLoop(int index)
        {
            while (!shutdown.IsCancellationRequested)
            {
                try
                {
                    var job = Take(index);
                    if (job == null)
                    {
                        signal.Wait(1000, shutdown.Token);
                        continue;
                    }

                    string result = null;
                    try
                    {
                        result = Process(job);
                    }
                    catch (Exception e)
                    {
                        logger.Error(e, "Video preview fetch failed for " + job.Game.Name);
                    }
                    finally
                    {
                        lock (sync) { pending.Remove(job.Game.Id); }
                        job.Tcs.TrySetResult(result);
                    }

                    if (result != null) PreviewHub_RaiseOnUi(job.Game.Id);

                    if (job.Priority == PriorityLibrary)
                    {
                        Interlocked.Increment(ref backgroundDone);
                        if (result != null && IsOwnCacheFile(result)) Interlocked.Increment(ref backgroundFound);
                        CheckBackgroundFinished();
                    }
                }
                catch (OperationCanceledException) { break; }
                catch (Exception e) { logger.Error(e, "Video preview worker error"); }
            }
        }

        private void CheckBackgroundFinished()
        {
            bool finished;
            lock (sync) { finished = queues[PriorityLibrary].Count == 0 && !pending.Values.Any(j => j.Priority == PriorityLibrary); }
            if (!finished) return;
            int queued = Interlocked.Exchange(ref backgroundQueued, 0);
            int done = Interlocked.Exchange(ref backgroundDone, 0);
            int found = Interlocked.Exchange(ref backgroundFound, 0);
            bool notify = notifyBackgroundDone;
            notifyBackgroundDone = false;
            logger.Info(string.Format("Background preview build finished: {0} of {1} games got a preview.", found, done));
            if (!notify || (queued == 0 && done == 0)) return;
            api.Notifications.Add(new NotificationMessage(
                "ReskinVideoPreviews_BackgroundDone",
                string.Format("Video previews: finished building previews. {0} of {1} games got a video.", found, done),
                NotificationType.Info));
        }

        private void PreviewHub_RaiseOnUi(Guid gameId)
        {
            var app = System.Windows.Application.Current;
            if (app == null) return;
            app.Dispatcher.BeginInvoke(new Action(() => PreviewHub.RaiseVideoAvailable(gameId)));
        }

        public void Shutdown()
        {
            shutdown.Cancel();
            KillRunningProcesses(); // half-built files are cleaned up on the next start
        }

        // ------------------------------------------------------------------ fetching

        private string Process(FetchJob job)
        {
            var id = job.Game.Id;
            var local = FindOwnVideo(id);
            if (local != null)
            {
                // Promote a temp-only video to the persistent cache if we now want to keep it.
                var tempFile = Path.Combine(TempDir, OwnFileName(id));
                if (job.Persistent && string.Equals(local, tempFile, StringComparison.OrdinalIgnoreCase))
                {
                    var target = Path.Combine(PersistentDir, OwnFileName(id));
                    try { Directory.CreateDirectory(PersistentDir); File.Move(tempFile, target); IndexOwnFile(target); return target; }
                    catch { }
                }
                return local;
            }

            var s = Settings;
            var dir = job.Persistent ? PersistentDir : TempDir;
            var output = Path.Combine(dir, OwnFileName(id));

            if (!s.AllowOnlineFetch)
            {
                // Offline: we can still cut a highlight reel from a trailer EML already downloaded.
                Directory.CreateDirectory(dir);
                if (TryEmlTrailer(job.Game, output, s)) { IndexOwnFile(output); return output; }
                return FindEmlVideo(id);
            }
            if (!job.IgnoreMissing && IsKnownMissing(id)) return FindEmlVideo(id);

            Directory.CreateDirectory(dir);

            bool transient = false;
            bool ok = false;
            if (s.UseSteam)
            {
                try { ok = TrySteam(job.Game, output, s); }
                catch (WebException e) { transient = IsTransient(e); logger.Warn(e, "Steam video lookup failed: " + job.Game.Name); }
                catch (Exception e) { logger.Warn(e, "Steam video lookup failed: " + job.Game.Name); }
            }
            bool youTubeSkipped;
            lock (youTubeErrorThisSession) { youTubeSkipped = youTubeErrorThisSession.Contains(id); }
            // Steam was rate-limited / unreachable: retry later rather than settle for a worse source.
            if (!ok && transient) return FindEmlVideo(id);
            if (!ok && s.UseYouTubeFallback && !youTubeSkipped)
            {
                bool toolError = false;
                try { ok = TryYouTube(job.Game, output, s, out toolError); }
                catch (Exception e) { toolError = true; logger.Warn(e, "YouTube video lookup failed: " + job.Game.Name); }
                if (!ok && toolError)
                {
                    transient = true;
                    lock (youTubeErrorThisSession) { youTubeErrorThisSession.Add(id); }
                }
            }
            else if (!ok && youTubeSkipped)
            {
                transient = true;
            }
            if (!ok)
            {
                try { ok = TryEmlTrailer(job.Game, output, s); }
                catch (Exception e) { logger.Warn(e, "Highlight reel from local trailer failed: " + job.Game.Name); }
            }

            if (ok)
            {
                lock (indexLock) { stale.Remove(id); }
                IndexOwnFile(output);
                lock (sync) { missing.Remove(id); }
                SaveMissing();
                return output;
            }

            // A build stopped because Playnite is closing says nothing about whether a video exists.
            if (!transient && !shuttingDown)
            {
                lock (sync) { missing[id] = DateTime.UtcNow; }
                SaveMissing();
            }
            return FindEmlVideo(id);
        }

        private bool TryEmlTrailer(GameInfo game, string output, VideoPreviewSettings s)
        {
            if (s.PreviewStyle != PreviewStyle.HighlightReel || !s.UseExtraMetadataVideos) return false;
            var trailer = FindEmlTrailer(game.Id);
            var ffmpeg = ResolveFfmpeg();
            if (trailer == null || ffmpeg == null) return false;
            bool built = HighlightReel.Build(ffmpeg, trailer, s.SceneCount, s.SceneSeconds, s.MaxVideoHeight, output);
            if (built) logger.Info(game.Name + ": preview built from Extra Metadata Loader trailer");
            return built;
        }

        private static bool IsTransient(WebException e)
        {
            var response = e.Response as HttpWebResponse;
            if (response == null) return true; // no connection / DNS / timeout
            var code = (int)response.StatusCode;
            if (code == 429 || code == 403 || code >= 500)
            {
                Thread.Sleep(30000); // rate limited, back off
                return true;
            }
            return false;
        }

        // ---- Steam

        private class SteamSearchResult { public List<SteamSearchItem> items { get; set; } }
        private class SteamSearchItem { public string type { get; set; } public string name { get; set; } public int id { get; set; } }
        private class SteamAppDetails { public bool success { get; set; } public SteamAppData data { get; set; } }
        private class SteamAppData { public List<SteamMovie> movies { get; set; } }
        internal class SteamMovie
        {
            public long id { get; set; }
            public string name { get; set; }
            public bool highlight { get; set; }
            public string hls_h264 { get; set; }
            public Dictionary<string, string> mp4 { get; set; }
            public Dictionary<string, string> webm { get; set; }
        }

        private bool TrySteam(GameInfo game, string output, VideoPreviewSettings s)
        {
            var ffmpeg = ResolveFfmpeg();
            if (ffmpeg == null)
            {
                logger.Warn("ffmpeg not found, can't fetch Steam videos.");
                return false;
            }

            int appId = ResolveSteamAppId(game);
            if (appId <= 0) return false;

            var json = HttpGet("https://store.steampowered.com/api/appdetails?appids=" + appId + "&filters=movies&l=english");
            // Apps without trailers come back as "data": [] (an array), which wouldn't deserialize.
            if (json == null || json.IndexOf("\"movies\"", StringComparison.Ordinal) < 0) return false;
            var details = Serialization.FromJson<Dictionary<string, SteamAppDetails>>(json);
            SteamAppDetails entry;
            if (details == null || !details.TryGetValue(appId.ToString(), out entry) || entry == null || !entry.success
                || entry.data == null || entry.data.movies == null || entry.data.movies.Count == 0)
            {
                return false;
            }

            var movies = RankMovies(entry.data.movies);
            logger.Info(game.Name + ": trailer ranking: " + string.Join(" > ", movies.Take(4).Select(m => "'" + m.name + "'")));
            foreach (var movie in movies.Take(3))
            {
                string videoUrl = null, audioUrl = null;
                bool copy = true;
                if (!string.IsNullOrEmpty(movie.hls_h264))
                {
                    ResolveHlsVariant(movie.hls_h264, s.MaxVideoHeight, out videoUrl, out audioUrl);
                }
                else if (movie.mp4 != null && movie.mp4.Count > 0)
                {
                    string url;
                    videoUrl = movie.mp4.TryGetValue("480", out url) ? url : movie.mp4.Values.First();
                }
                else if (movie.webm != null && movie.webm.Count > 0)
                {
                    string url;
                    videoUrl = movie.webm.TryGetValue("480", out url) ? url : movie.webm.Values.First();
                    copy = false; // VP8/VP9 isn't playable by WPF, transcode
                }

                if (videoUrl == null) continue;
                bool built = s.PreviewStyle == PreviewStyle.HighlightReel
                    ? BuildReelFromStream(ffmpeg, videoUrl, audioUrl, output, s)
                    : RunFfmpegClip(ffmpeg, videoUrl, audioUrl, copy, output, s);
                if (built)
                {
                    logger.Info(game.Name + ": preview built from Steam trailer '" + movie.name + "'");
                    return true;
                }
            }
            return false;
        }

        /// <summary>Download the whole trailer (stream copy, fast), then cut the highlight reel locally.</summary>
        private bool BuildReelFromStream(string ffmpeg, string videoUrl, string audioUrl, string output, VideoPreviewSettings s)
        {
            var src = output + ".src.mkv";
            try
            {
                var sb = new StringBuilder("-hide_banner -loglevel error -nostdin -y ");
                sb.AppendFormat("-i \"{0}\" ", videoUrl);
                if (audioUrl != null) sb.AppendFormat("-i \"{0}\" ", audioUrl);
                // 5 minutes is plenty for 8 shots; longer videos only cost bandwidth.
                sb.Append("-t 300 -map 0:v:0 ");
                sb.Append(audioUrl != null ? "-map 1:a:0? " : "-map 0:a:0? ");
                sb.AppendFormat("-c copy -f matroska \"{0}\"", src);
                if (!RunProcess(ffmpeg, sb.ToString(), 240)) return false;
                if (!File.Exists(src) || new FileInfo(src).Length < 100 * 1024) return false;
                return HighlightReel.Build(ffmpeg, src, s.SceneCount, s.SceneSeconds, s.MaxVideoHeight, output);
            }
            finally
            {
                TryDelete(src);
            }
        }

        // Words in Steam trailer names, weighted towards real gameplay of the base game.
        private static readonly KeyValuePair<string, int>[] trailerWords =
        {
            new KeyValuePair<string, int>("gameplay", 60),
            new KeyValuePair<string, int>("showcase", 15),
            new KeyValuePair<string, int>("launch", 30),
            new KeyValuePair<string, int>("release trailer", 25),
            new KeyValuePair<string, int>("official trailer", 20),
            new KeyValuePair<string, int>("accolade", 15),
            new KeyValuePair<string, int>("60 fps", 10),
            new KeyValuePair<string, int>("60fps", 10),
            new KeyValuePair<string, int>("trailer", 5),
            new KeyValuePair<string, int>("reaction", -90),
            new KeyValuePair<string, int>("reacts", -90),
            new KeyValuePair<string, int>("streamer", -70),
            new KeyValuePair<string, int>("influencer", -70),
            new KeyValuePair<string, int>("creator", -40),
            new KeyValuePair<string, int>("community", -20),
            new KeyValuePair<string, int>("testimonial", -60),
            new KeyValuePair<string, int>("podcast", -70),
            new KeyValuePair<string, int>("anime", -90),
            new KeyValuePair<string, int>("animated", -60),
            new KeyValuePair<string, int>("cgi", -60),
            new KeyValuePair<string, int>("cinematic", -50),
            new KeyValuePair<string, int>("live action", -60),
            new KeyValuePair<string, int>("live-action", -60),
            new KeyValuePair<string, int>("short film", -60),
            new KeyValuePair<string, int>("cast", -50),
            new KeyValuePair<string, int>("interview", -60),
            new KeyValuePair<string, int>("developer", -45),
            new KeyValuePair<string, int>("dev diary", -50),
            new KeyValuePair<string, int>("behind the scenes", -60),
            new KeyValuePair<string, int>("documentary", -60),
            new KeyValuePair<string, int>("soundtrack", -50),
            new KeyValuePair<string, int>("music video", -60),
            new KeyValuePair<string, int>("story", -15),
            new KeyValuePair<string, int>("teaser", -30),
            new KeyValuePair<string, int>("announce", -25),
            new KeyValuePair<string, int>("reveal", -15),
            new KeyValuePair<string, int>("release date", -15),
            new KeyValuePair<string, int>("pre-order", -40),
            new KeyValuePair<string, int>("preorder", -40),
            new KeyValuePair<string, int>("update", -45),
            new KeyValuePair<string, int>("patch", -45),
            new KeyValuePair<string, int>("season", -35),
            new KeyValuePair<string, int>("dlc", -40),
            new KeyValuePair<string, int>("expansion", -40),
            new KeyValuePair<string, int>("online", -30),
            new KeyValuePair<string, int>("event", -25),
            new KeyValuePair<string, int>("collab", -40),
            new KeyValuePair<string, int>("crossover", -40),
            new KeyValuePair<string, int>("edition", -15),
            new KeyValuePair<string, int>(" pass ", -20),
            new KeyValuePair<string, int>("free weekend", -40),
            new KeyValuePair<string, int>(" sale", -30),
            new KeyValuePair<string, int>("game awards", -10),
            new KeyValuePair<string, int>("editor", -30),
            new KeyValuePair<string, int>("early access", -10),
            new KeyValuePair<string, int>("overview", -10)
        };

        /// <summary>
        /// Orders Steam trailers so that real gameplay of the base game comes first. Steam lists the
        /// newest videos first, which are often update/DLC/anime/pre-order trailers, so older videos
        /// get a small bonus too.
        /// </summary>
        internal static List<SteamMovie> RankMovies(List<SteamMovie> movies)
        {
            var byAge = movies.OrderBy(m => m.id).ToList();
            int n = byAge.Count;
            return movies
                .Select(m =>
                {
                    var name = " " + Regex.Replace((m.name ?? string.Empty).ToLowerInvariant(), "[_|]", " ") + " ";
                    int score = 0;
                    foreach (var w in trailerWords)
                    {
                        if (name.Contains(w.Key)) score += w.Value;
                    }
                    if (m.highlight) score += 3;
                    if (n > 1) score += (int)Math.Round(15.0 * (n - 1 - byAge.IndexOf(m)) / (n - 1));
                    return new { Movie = m, Score = score };
                })
                .OrderByDescending(x => x.Score)
                .Select(x => x.Movie)
                .ToList();
        }

        private int ResolveSteamAppId(GameInfo game)
        {
            int id;
            if (game.PluginId == steamPluginId && int.TryParse(game.GameId, out id)) return id;

            foreach (var url in game.LinkUrls)
            {
                var m = Regex.Match(url, @"store\.steampowered\.com/app/(\d+)", RegexOptions.IgnoreCase);
                if (m.Success && int.TryParse(m.Groups[1].Value, out id)) return id;
            }

            if (string.IsNullOrWhiteSpace(game.Name)) return 0;
            // An emulated PS2 "Super Farm" or DOS "Doom" is not the Steam game with the same name.
            if (YouTubeMatch.IsRetro(YouTubeMatch.PlatformTag(game))) return 0;
            var key = Normalize(game.Name);
            lock (steamIdCache)
            {
                if (steamIdCache.TryGetValue(key, out id)) return id;
            }

            var term = Regex.Replace(game.Name, @"[™®©]", "").Trim();
            var json = HttpGet("https://store.steampowered.com/api/storesearch/?term=" + Uri.EscapeDataString(term) + "&l=english&cc=US");
            var result = Serialization.FromJson<SteamSearchResult>(json);
            id = 0;
            if (result != null && result.items != null)
            {
                var exact = result.items.FirstOrDefault(i => Normalize(i.name) == key);
                if (exact == null)
                {
                    var stripped = Normalize(StripEdition(game.Name));
                    exact = result.items.FirstOrDefault(i => Normalize(StripEdition(i.name)) == stripped);
                }
                if (exact != null) id = exact.id;
            }
            lock (steamIdCache) { steamIdCache[key] = id; }
            return id;
        }

        private static string Normalize(string name)
        {
            if (string.IsNullOrEmpty(name)) return string.Empty;
            var s = name.ToLowerInvariant().Replace("&", "and");
            var sb = new StringBuilder();
            foreach (var c in s)
            {
                if (char.IsLetterOrDigit(c)) sb.Append(c);
            }
            return sb.ToString();
        }

        private static string StripEdition(string name)
        {
            if (string.IsNullOrEmpty(name)) return string.Empty;
            var s = Regex.Replace(name, @"\(.*?\)|\[.*?\]", " ");
            s = Regex.Replace(s,
                @"[-:–—]?\s*(the\s+)?(goty|game of the year|definitive|complete|deluxe|ultimate|enhanced|remastered|gold|special|anniversary|digital deluxe|standard|premium|director'?s cut)(\s+(edition|version))?\s*$",
                "", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"\s+edition\s*$", "", RegexOptions.IgnoreCase);
            return s.Trim();
        }

        private void ResolveHlsVariant(string masterUrl, int maxHeight, out string videoUrl, out string audioUrl)
        {
            videoUrl = masterUrl;
            audioUrl = null;
            string master;
            try { master = HttpGet(masterUrl); }
            catch (WebException) { return; } // let ffmpeg try the master directly

            if (master == null || !master.Contains("#EXTM3U") || !master.Contains("#EXT-X-STREAM-INF")) return;

            var baseUri = new Uri(masterUrl);
            var lines = master.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            var variants = new List<KeyValuePair<int, string>>();
            string defaultAudio = null, anyAudio = null;
            for (int i = 0; i < lines.Length; i++)
            {
                var line = lines[i].Trim();
                if (line.StartsWith("#EXT-X-MEDIA:", StringComparison.OrdinalIgnoreCase) && line.Contains("TYPE=AUDIO"))
                {
                    var uri = Regex.Match(line, "URI=\"([^\"]+)\"");
                    if (uri.Success)
                    {
                        var abs = new Uri(baseUri, uri.Groups[1].Value).AbsoluteUri;
                        if (anyAudio == null) anyAudio = abs;
                        if (line.Contains("DEFAULT=YES") && defaultAudio == null) defaultAudio = abs;
                    }
                }
                else if (line.StartsWith("#EXT-X-STREAM-INF:", StringComparison.OrdinalIgnoreCase))
                {
                    var res = Regex.Match(line, @"RESOLUTION=(\d+)x(\d+)");
                    int height = res.Success ? int.Parse(res.Groups[2].Value) : 0;
                    for (int j = i + 1; j < lines.Length; j++)
                    {
                        var next = lines[j].Trim();
                        if (next.StartsWith("#")) continue;
                        variants.Add(new KeyValuePair<int, string>(height, new Uri(baseUri, next).AbsoluteUri));
                        i = j;
                        break;
                    }
                }
            }

            if (variants.Count == 0) return;
            var fitting = variants.Where(v => v.Key > 0 && v.Key <= maxHeight).OrderByDescending(v => v.Key).ToList();
            videoUrl = fitting.Count > 0 ? fitting[0].Value : variants.OrderBy(v => v.Key).First().Value;
            audioUrl = defaultAudio ?? anyAudio;
        }

        // ---- YouTube (yt-dlp)

        private bool TryYouTube(GameInfo game, string output, VideoPreviewSettings s, out bool toolError)
        {
            toolError = false;
            var ytdlp = ResolveYtDlp();
            var ffmpeg = ResolveFfmpeg();
            if (ytdlp == null || ffmpeg == null || string.IsNullOrWhiteSpace(game.Name)) return false;

            var cookies = ResolveCookies();
            var tag = YouTubeMatch.PlatformTag(game);
            YouTubeMatch.Candidate pick = null;
            foreach (var query in YouTubeMatch.Queries(game.Name, tag))
            {
                var search = new StringBuilder("--ignore-config --no-warnings --flat-playlist --encoding utf-8 ");
                if (cookies != null) search.AppendFormat("--cookies \"{0}\" ", cookies);
                search.Append("--print \"%(id)s|%(duration)s|%(live_status)s|%(title)s\" ");
                search.AppendFormat("\"ytsearch12:{0}\"", query.Replace("\"", ""));
                string found;
                if (!RunProcess(ytdlp, search.ToString(), 90, out found))
                {
                    toolError = true;
                    return false;
                }
                var candidate = YouTubeMatch.Pick(YouTubeMatch.ParseSearch(found), game.Name, tag);
                if (candidate != null && (pick == null || candidate.Score > pick.Score)) pick = candidate;
                if (pick != null && pick.Score >= YouTubeMatch.GoodScore) break;
            }
            if (pick == null)
            {
                logger.Info(game.Name + ": no YouTube video matches" + (tag != null ? " (" + tag + ")" : ""));
                return false;
            }
            logger.Info(game.Name + ": YouTube video '" + pick.Title + "' (" + pick.Why + ", score " + pick.Score + ")");

            var tmpBase = output + ".yt";
            int h = s.MaxVideoHeight;
            bool reel = s.PreviewStyle == PreviewStyle.HighlightReel;
            if (reel && pick.Duration > LongVideoSeconds)
            {
                if (BuildReelFromLongVideo(ytdlp, ffmpeg, pick.Id, cookies, output, s, out toolError))
                {
                    logger.Info(game.Name + ": preview built from YouTube video");
                    return true;
                }
                if (toolError || shuttingDown) return false;
                // The start of this file isn't readable on its own (index at the end): get all of it.
                logger.Info(game.Name + ": downloading the whole YouTube video");
            }

            var sb = new StringBuilder();
            sb.Append("--no-playlist --no-warnings --quiet --no-progress --ignore-config ");
            sb.AppendFormat("-f \"bv*[height<={0}][vcodec^=avc1]+ba[acodec^=mp4a]/b[height<={0}][vcodec^=avc1]/bv*[height<={0}]+ba/b[height<={0}]/b\" ", h);
            sb.Append("--merge-output-format mp4 ");
            sb.AppendFormat("--ffmpeg-location \"{0}\" ", ffmpeg);
            if (!reel && s.ClipLengthSeconds > 0)
            {
                sb.AppendFormat("--download-sections \"*{0}-{1}\" ", s.ClipStartSeconds, s.ClipStartSeconds + s.ClipLengthSeconds);
            }
            if (cookies != null) sb.AppendFormat("--cookies \"{0}\" ", cookies);
            sb.AppendFormat("-o \"{0}.%(ext)s\" ", tmpBase);
            sb.AppendFormat("\"https://www.youtube.com/watch?v={0}\"", pick.Id);

            CleanupYtTemp(tmpBase);
            try
            {
                string so, se;
                if (!RunProcess(ytdlp, sb.ToString(), 420, out so, out se))
                {
                    toolError = true;
                    return false;
                }
                var produced = Directory.GetFiles(Path.GetDirectoryName(tmpBase), Path.GetFileName(tmpBase) + ".*")
                    .FirstOrDefault(f => f.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase));
                if (produced == null || new FileInfo(produced).Length < 50 * 1024) return false;

                if (reel)
                {
                    bool built = HighlightReel.Build(ffmpeg, produced, s.SceneCount, s.SceneSeconds, s.MaxVideoHeight, output);
                    if (built) logger.Info(game.Name + ": preview built from YouTube video");
                    return built;
                }

                // WPF can only decode H.264 reliably; transcode anything else.
                var codec = ProbeVideoCodec(ffmpeg, produced);
                if (codec == "h264")
                {
                    ReplaceFile(produced, output);
                    return true;
                }
                return RunFfmpegClip(ffmpeg, produced, null, false, output, s, false);
            }
            finally
            {
                CleanupYtTemp(tmpBase);
            }
        }

        private const int LongVideoSeconds = 480;

        /// <summary>
        /// Long gameplay videos (typical for older games) are 20 minutes to hours. Downloading a
        /// section through ffmpeg is throttled by YouTube to about playback speed, so instead yt-dlp's
        /// fast downloader fetches the start of the video and is stopped once there is enough for a
        /// reel (about 10 minutes at 480p). Video and audio download in parallel.
        /// </summary>
        private bool BuildReelFromLongVideo(string ytdlp, string ffmpeg, string videoId, string cookies, string output, VideoPreviewSettings s, out bool toolError)
        {
            toolError = false;
            int h = s.MaxVideoHeight;
            long budget = (h <= 480 ? 60L : h <= 720 ? 100L : 160L) * 1024 * 1024;
            var url = "https://www.youtube.com/watch?v=" + videoId;
            var common = "--no-playlist --no-warnings --quiet --no-progress --ignore-config --no-part "
                + (cookies != null ? "--cookies \"" + cookies + "\" " : "");
            var vBase = output + ".ytv";
            var aBase = output + ".yta";
            var src = output + ".src.mkv";
            CleanupYtTemp(vBase);
            CleanupYtTemp(aBase);
            try
            {
                // Plain https formats only: HLS downloads in fragments that are only joined at the end.
                var vArgs = string.Format("{0}-f \"bv*[height<={1}][vcodec^=avc1][protocol^=http]/bv*[height<={1}][protocol^=http]\" -o \"{2}.%(ext)s\" \"{3}\"", common, h, vBase, url);
                var aArgs = string.Format("{0}-f \"ba[acodec^=mp4a][protocol^=http]/ba[protocol^=http]\" -o \"{1}.%(ext)s\" \"{2}\"", common, aBase, url);
                var audioTask = Task.Run(() => DownloadPrefix(ytdlp, aArgs, aBase, 12L * 1024 * 1024, 300));
                var video = DownloadPrefix(ytdlp, vArgs, vBase, budget, 300);
                var audio = audioTask.Result;
                if (video == null)
                {
                    toolError = true;
                    return false;
                }

                // Cut-off files read fine up to where they end, as long as their index is at the
                // start. Remux into one clean source; without sound if only the audio isn't readable.
                foreach (var withAudio in audio != null ? new[] { true, false } : new[] { false })
                {
                    var args = new StringBuilder("-hide_banner -loglevel error -nostdin -y ");
                    args.AppendFormat("-i \"{0}\" ", video);
                    if (withAudio) args.AppendFormat("-i \"{0}\" -map 0:v:0 -map 1:a:0 -shortest ", audio);
                    else args.Append("-map 0:v:0 ");
                    args.AppendFormat("-c copy -f matroska \"{0}\"", src);
                    string so, se;
                    RunProcess(ffmpeg, args.ToString(), 120, out so, out se, 0, 1);
                    if (File.Exists(src) && new FileInfo(src).Length >= 1024 * 1024) break;
                    TryDelete(src);
                }
                if (!File.Exists(src)) return false;
                return HighlightReel.Build(ffmpeg, src, s.SceneCount, s.SceneSeconds, s.MaxVideoHeight, output);
            }
            finally
            {
                CleanupYtTemp(vBase);
                CleanupYtTemp(aBase);
                TryDelete(src);
            }
        }

        /// <summary>Runs a yt-dlp download and stops it once the file reaches <paramref name="maxBytes"/>.</summary>
        private static string DownloadPrefix(string ytdlp, string args, string outBase, long maxBytes, int timeoutSeconds)
        {
            if (shuttingDown) return null;
            var dir = Path.GetDirectoryName(outBase);
            var prefix = Path.GetFileName(outBase) + ".";
            Func<string> find = () =>
            {
                try { return Directory.GetFiles(dir, prefix + "*").FirstOrDefault(f => !f.EndsWith(".ytdl", StringComparison.OrdinalIgnoreCase)); }
                catch { return null; }
            };
            // Explorer-style sizes lag behind for files being written; ask the open file instead.
            Func<string, long> size = f =>
            {
                try { using (var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) return fs.Length; }
                catch { return 0; }
            };

            var psi = new ProcessStartInfo(ytdlp, args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                WindowStyle = ProcessWindowStyle.Hidden
            };
            psi.EnvironmentVariables["PYTHONIOENCODING"] = "utf-8";
            using (var proc = new Process { StartInfo = psi })
            {
                var error = new StringBuilder();
                proc.OutputDataReceived += (s, e) => { };
                proc.ErrorDataReceived += (s, e) => { if (e.Data != null) lock (error) error.AppendLine(e.Data); };
                proc.Start();
                lock (runningProcesses) { runningProcesses.Add(proc); }
                try { proc.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }
                try
                {
                    proc.BeginOutputReadLine();
                    proc.BeginErrorReadLine();
                    var started = DateTime.UtcNow;
                    bool stopped = false;
                    while (!proc.WaitForExit(250))
                    {
                        if (shuttingDown) { KillTree(proc); return null; }
                        var file = find();
                        if (file != null && size(file) >= maxBytes) { stopped = true; KillTree(proc); break; }
                        if (DateTime.UtcNow - started > TimeSpan.FromSeconds(timeoutSeconds))
                        {
                            KillTree(proc);
                            logger.Warn("Process timed out: " + Path.GetFileName(ytdlp));
                            return null;
                        }
                    }
                    proc.WaitForExit(5000);
                    if (shuttingDown) return null;
                    if (!stopped && proc.HasExited && proc.ExitCode != 0)
                    {
                        string err;
                        lock (error) err = error.ToString();
                        logger.Warn(Path.GetFileName(ytdlp) + " exited with " + proc.ExitCode + ": " + (err.Length > 2000 ? err.Substring(err.Length - 2000) : err));
                        return null;
                    }
                    var result = find();
                    return result != null && size(result) > 100 * 1024 ? result : null;
                }
                finally
                {
                    lock (runningProcesses) { runningProcesses.Remove(proc); }
                }
            }
        }

        /// <summary>
        /// Kills a process and its children: yt-dlp.exe is a launcher that runs the real download in
        /// a child process, which would otherwise keep going.
        /// </summary>
        private static void KillTree(Process proc)
        {
            try { if (proc.HasExited) return; } catch { return; }
            try
            {
                using (var kill = System.Diagnostics.Process.Start(new ProcessStartInfo("taskkill", "/PID " + proc.Id + " /T /F")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden
                }))
                {
                    if (kill != null) kill.WaitForExit(2000);
                }
            }
            catch { }
            try { if (!proc.HasExited) proc.Kill(); } catch { }
        }

        private static void CleanupYtTemp(string tmpBase)
        {
            try
            {
                var dir = Path.GetDirectoryName(tmpBase);
                if (!Directory.Exists(dir)) return;
                foreach (var f in Directory.GetFiles(dir, Path.GetFileName(tmpBase) + "*")) TryDelete(f);
            }
            catch { }
        }

        private static string ProbeVideoCodec(string ffmpeg, string file)
        {
            var ffprobe = Path.Combine(Path.GetDirectoryName(ffmpeg), "ffprobe.exe");
            if (!File.Exists(ffprobe)) return null;
            string stdout;
            if (!RunProcess(ffprobe, "-v error -select_streams v:0 -show_entries stream=codec_name -of default=nw=1:nk=1 \"" + file + "\"", 30, out stdout))
                return null;
            return (stdout ?? string.Empty).Trim().ToLowerInvariant();
        }

        // ---- ffmpeg

        private bool RunFfmpegClip(string ffmpeg, string videoUrl, string audioUrl, bool copy, string output, VideoPreviewSettings s, bool applyClip = true)
        {
            int start = applyClip ? Math.Max(0, s.ClipStartSeconds) : 0;
            int length = applyClip ? Math.Max(0, s.ClipLengthSeconds) : 0;
            var part = output + ".part.mp4";

            for (int attempt = 0; attempt < 2; attempt++)
            {
                var sb = new StringBuilder("-hide_banner -loglevel error -nostdin -y ");
                if (start > 0) sb.AppendFormat("-ss {0} ", start);
                sb.AppendFormat("-i \"{0}\" ", videoUrl);
                if (audioUrl != null)
                {
                    if (start > 0) sb.AppendFormat("-ss {0} ", start);
                    sb.AppendFormat("-i \"{0}\" ", audioUrl);
                }
                if (length > 0) sb.AppendFormat("-t {0} ", length);
                sb.Append("-map 0:v:0 ");
                sb.Append(audioUrl != null ? "-map 1:a:0? " : "-map 0:a:0? ");
                if (copy)
                {
                    sb.Append("-c copy ");
                }
                else
                {
                    sb.AppendFormat("-c:v libx264 -preset veryfast -crf 26 -pix_fmt yuv420p -vf \"scale=-2:min({0}\\,ih)\" -c:a aac -b:a 128k ", s.MaxVideoHeight);
                }
                sb.AppendFormat("-movflags +faststart -f mp4 \"{0}\"", part);

                TryDelete(part);
                bool ok = RunProcess(ffmpeg, sb.ToString(), 180);
                if (ok && File.Exists(part) && new FileInfo(part).Length > 50 * 1024)
                {
                    ReplaceFile(part, output);
                    return true;
                }
                TryDelete(part);
                if (start == 0) break;
                start = 0; // trailer may be shorter than the clip offset, retry from the start
            }
            return false;
        }

        private static void ReplaceFile(string source, string target)
        {
            TryDelete(target);
            File.Move(source, target);
        }

        internal static bool RunProcess(string exe, string args, int timeoutSeconds)
        {
            string ignored, ignoredErr;
            return RunProcess(exe, args, timeoutSeconds, out ignored, out ignoredErr);
        }

        internal static bool RunProcess(string exe, string args, int timeoutSeconds, out string stdout)
        {
            string ignoredErr;
            return RunProcess(exe, args, timeoutSeconds, out stdout, out ignoredErr);
        }

        private static readonly HashSet<Process> runningProcesses = new HashSet<Process>();
        private static volatile bool shuttingDown;

        /// <summary>Stops all running ffmpeg / yt-dlp processes (Playnite is closing).</summary>
        internal static void KillRunningProcesses()
        {
            shuttingDown = true;
            List<Process> procs;
            lock (runningProcesses) { procs = runningProcesses.ToList(); }
            foreach (var proc in procs) KillTree(proc);
        }

        internal static bool RunProcess(string exe, string args, int timeoutSeconds, out string stdout, out string stderr, params int[] okExitCodes)
        {
            if (shuttingDown) { stdout = null; stderr = null; return false; }
            stdout = null;
            stderr = null;
            if (okExitCodes == null || okExitCodes.Length == 0) okExitCodes = new[] { 0 };
            var psi = new ProcessStartInfo(exe, args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                WindowStyle = ProcessWindowStyle.Hidden
            };
            psi.EnvironmentVariables["PYTHONIOENCODING"] = "utf-8"; // yt-dlp: video titles in UTF-8
            using (var proc = new Process { StartInfo = psi })
            {
                var output = new StringBuilder();
                var error = new StringBuilder();
                proc.OutputDataReceived += (s, e) => { if (e.Data != null) lock (output) output.AppendLine(e.Data); };
                proc.ErrorDataReceived += (s, e) => { if (e.Data != null) lock (error) error.AppendLine(e.Data); };
                proc.Start();
                lock (runningProcesses) { runningProcesses.Add(proc); }
                // Builds run alongside the UI and possibly a game; never compete with them for CPU.
                try { proc.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }
                try
                {
                    proc.BeginOutputReadLine();
                    proc.BeginErrorReadLine();
                    if (!proc.WaitForExit(timeoutSeconds * 1000))
                    {
                        KillTree(proc);
                        logger.Warn("Process timed out: " + Path.GetFileName(exe));
                        return false;
                    }
                    proc.WaitForExit();
                    lock (output) stdout = output.ToString();
                    lock (error) stderr = error.ToString();
                    if (shuttingDown) return false;
                    if (!okExitCodes.Contains(proc.ExitCode))
                    {
                        var err = stderr.Length > 2000 ? stderr.Substring(stderr.Length - 2000) : stderr;
                        logger.Warn(Path.GetFileName(exe) + " exited with " + proc.ExitCode + ": " + err);
                        return false;
                    }
                    return true;
                }
                finally
                {
                    lock (runningProcesses) { runningProcesses.Remove(proc); }
                }
            }
        }

        // ---- tools

        private Dictionary<string, object> emlConfig;

        private string EmlSetting(string key)
        {
            try
            {
                if (emlConfig == null)
                {
                    var path = Path.Combine(api.Paths.ExtensionsDataPath, EmlPluginDataId, "config.json");
                    emlConfig = File.Exists(path)
                        ? Serialization.FromJsonFile<Dictionary<string, object>>(path)
                        : new Dictionary<string, object>();
                }
                object value;
                if (emlConfig.TryGetValue(key, out value) && value != null)
                {
                    var str = value.ToString();
                    return string.IsNullOrWhiteSpace(str) ? null : str;
                }
            }
            catch (Exception e)
            {
                logger.Warn(e, "Couldn't read Extra Metadata Loader settings");
                emlConfig = new Dictionary<string, object>();
            }
            return null;
        }

        private static string FirstExisting(params string[] paths)
        {
            foreach (var p in paths)
            {
                if (!string.IsNullOrWhiteSpace(p) && File.Exists(p)) return p;
            }
            return null;
        }

        private static string FindOnPath(string exe)
        {
            var path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
            foreach (var dir in path.Split(';'))
            {
                try
                {
                    if (string.IsNullOrWhiteSpace(dir)) continue;
                    var candidate = Path.Combine(dir.Trim(), exe);
                    if (File.Exists(candidate)) return candidate;
                }
                catch { }
            }
            return null;
        }

        public string ResolveFfmpeg()
        {
            return FirstExisting(Settings.FfmpegPath, EmlSetting("FfmpegPath")) ?? FindOnPath("ffmpeg.exe");
        }

        public string ResolveYtDlp()
        {
            return FirstExisting(Settings.YtDlpPath, EmlSetting("YoutubeDlPath")) ?? FindOnPath("yt-dlp.exe");
        }

        public string ResolveCookies()
        {
            return FirstExisting(Settings.YtDlpCookiesPath, EmlSetting("YoutubeCookiesPath"));
        }

        // ---- http

        private static readonly object steamApiGate = new object();
        private static DateTime lastSteamApiCall = DateTime.MinValue;

        /// <summary>
        /// The Steam store API allows roughly 200 requests per 5 minutes per IP. Parallel builds share
        /// this gate so a library-wide prebuild never gets the machine rate-limited.
        /// </summary>
        private static void WaitForSteamApi(string url)
        {
            if (url.IndexOf("store.steampowered.com/api/", StringComparison.OrdinalIgnoreCase) < 0) return;
            lock (steamApiGate)
            {
                var wait = lastSteamApiCall + TimeSpan.FromMilliseconds(1600) - DateTime.UtcNow;
                if (wait > TimeSpan.Zero) Thread.Sleep(wait);
                lastSteamApiCall = DateTime.UtcNow;
            }
        }

        private static string HttpGet(string url)
        {
            WaitForSteamApi(url);
            var request = (HttpWebRequest)WebRequest.Create(url);
            request.UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64)";
            request.Timeout = 20000;
            request.ReadWriteTimeout = 20000;
            request.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
            request.Headers[HttpRequestHeader.Cookie] = "birthtime=0; lastagecheckage=1-January-1980; mature_content=1; wants_mature_content=1";
            using (var response = (HttpWebResponse)request.GetResponse())
            using (var reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8))
            {
                return reader.ReadToEnd();
            }
        }

        // ---- missing list persistence

        private string MissingFile { get { return Path.Combine(dataDir, "missing.json"); } }

        private void LoadMissing()
        {
            try
            {
                if (File.Exists(MissingFile))
                {
                    var loaded = Serialization.FromJsonFile<Dictionary<Guid, DateTime>>(MissingFile);
                    if (loaded != null) missing = loaded;
                }
            }
            catch (Exception e) { logger.Warn(e, "Couldn't load missing video list"); }
        }

        private void SaveMissing()
        {
            try
            {
                Directory.CreateDirectory(dataDir);
                string json;
                lock (sync) { json = Serialization.ToJson(missing, true); }
                File.WriteAllText(MissingFile, json);
            }
            catch (Exception e) { logger.Warn(e, "Couldn't save missing video list"); }
        }

        private static bool TryDelete(string path)
        {
            try
            {
                if (File.Exists(path)) { File.Delete(path); return true; }
            }
            catch { }
            return false;
        }
    }
}
