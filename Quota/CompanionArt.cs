using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

namespace ChinaClock
{
    internal enum CompanionAction
    {
        Idle,
        Happy,
        Working,
        Success,
        Warning,
        Greeting,
        Night,
        Stretch,
        Water,
        Cheer,
        Comfort,
        Error,
        Shy,
        Love,
        Calendar,
        Reminder,
        Writing,
        Sit,
        Lean,
        Peek,
        Pet,
        Drag,
        Sleep,
        Hair,
        Orange,
        Birthday
    }

    // 内置透明帧随 EXE 分发；用户可在数据目录 companion 中逐动作覆盖。
    // 外部包只读取 manifest.json 与安全的相对 PNG 路径，不执行脚本、不读取 GIF。
    internal sealed class CompanionArt : IDisposable
    {
        internal const int FrameWidth = 256;
        internal const int FrameHeight = 384;
        private const int ExternalSourceWidth = 512;
        private const int ExternalSourceHeight = 768;
        private const int MaxExternalManifestBytes = 1024 * 1024;
        private const int MaxExternalPngBytes = 4 * 1024 * 1024;
        private static readonly string[] Names =
        {
            "idle", "happy", "working", "success", "warning", "greeting", "night",
            "stretch", "water", "cheer", "comfort", "error", "shy", "love",
            "calendar", "reminder", "writing", "sit", "lean", "peek", "pet", "drag",
            "sleep", "hair", "orange", "birthday"
        };

        private Bitmap[][] _frames;
        private int[][] _durations;
        private bool[] _available;
        private int[][] _builtInDurations;
        private bool[] _builtInAvailable;
        private bool[] _externalOverrides;
        private string[][] _externalPaths;
        private readonly string _externalDirectory;
        private readonly Func<string, Stream> _resourceLoader;
        private readonly object _sync = new object();
        private bool _disposed;

        private CompanionArt(Bitmap[][] frames, int[][] durations, bool[] available,
            string externalDirectory, Func<string, Stream> resourceLoader)
        {
            _frames = frames;
            _durations = durations;
            _available = available;
            _builtInDurations = (int[][])durations.Clone();
            _builtInAvailable = (bool[])available.Clone();
            _externalOverrides = new bool[Names.Length];
            _externalPaths = new string[Names.Length][];
            _externalDirectory = externalDirectory;
            _resourceLoader = resourceLoader;
        }

        internal static string DefaultExternalDirectory
        {
            get { return Path.Combine(AgendaStore.DataDir, "companion"); }
        }

        internal static int ActionCount { get { return Names.Length; } }
        internal int AvailableActionCount
        {
            get
            {
                lock (_sync)
                {
                    int count = 0;
                    if (!_disposed) foreach (bool available in _available) if (available) count++;
                    return count;
                }
            }
        }
        internal int LoadedClipCount
        {
            get
            {
                lock (_sync)
                {
                    int count = 0;
                    if (!_disposed) foreach (Bitmap[] clip in _frames) if (clip != null) count++;
                    return count;
                }
            }
        }
        internal int ExternalActionCount { get; private set; }
        internal int ExternalErrorCount { get; private set; }
        internal int ExternalSkippedCount { get; private set; }

        internal string ExternalSummary
        {
            get
            {
                if (ExternalActionCount == 0 && ExternalErrorCount == 0 && ExternalSkippedCount == 0)
                    return "未发现自定义资源；当前可用 " + AvailableActionCount + " 个动作，缺失的可选动作会自动跳过";
                string text = "已加载 " + ExternalActionCount + " 个自定义动作";
                if (ExternalSkippedCount > 0) text += "；" + ExternalSkippedCount + " 个可选动作已跳过";
                if (ExternalErrorCount > 0) text += "；" + ExternalErrorCount + " 个动作无效，已回退内置资源";
                return text;
            }
        }

        internal static CompanionArt Load() { return Load(DefaultExternalDirectory); }

        internal static CompanionArt Load(string externalDirectory)
        {
            Assembly assembly = typeof(CompanionArt).Assembly;
            return Load(externalDirectory, assembly.GetManifestResourceStream);
        }

        // 资源读取委托也用于验证缺少可选嵌入帧时的降级；idle 始终必须可用。
        internal static CompanionArt Load(string externalDirectory, Func<string, Stream> resourceLoader)
        {
            Bitmap[][] clips = new Bitmap[Names.Length][];
            int[][] durations = new int[Names.Length][];
            bool[] available = new bool[Names.Length];
            try
            {
                Dictionary<string, object> timing;
                using (Stream stream = resourceLoader("ChinaClock.Companion.animations.json"))
                {
                    if (stream == null) throw new InvalidOperationException("Missing companion timing manifest");
                    using (StreamReader reader = new StreamReader(stream, Encoding.UTF8))
                        timing = Json.Obj(Json.Val(Json.Obj(Json.Parse(reader.ReadToEnd())), "animations"));
                }
                if (timing == null) throw new InvalidOperationException("Invalid companion timing manifest");
                for (int action = 0; action < Names.Length; action++)
                {
                    string resource = "ChinaClock.Companion." + Names[action] + ".png";
                    using (Stream stream = resourceLoader(resource))
                    {
                        if (stream == null)
                        {
                            if (action == (int)CompanionAction.Idle)
                                throw new InvalidOperationException("Missing companion resource: " + resource);
                            continue;
                        }
                        durations[action] = ReadDurations(Json.Obj(Json.Val(timing, Names[action])), 0);
                        available[action] = true;
                        if (!IsResident((CompanionAction)action)) continue;
                        using (Bitmap strip = new Bitmap(stream))
                        {
                            int count = durations[action].Length;
                            if (strip.Height != FrameHeight || strip.Width != FrameWidth * count)
                                throw new InvalidOperationException("Invalid companion frame bounds: " + resource);
                            clips[action] = new Bitmap[count];
                            for (int frame = 0; frame < count; frame++)
                                clips[action][frame] = strip.Clone(
                                    new Rectangle(frame * FrameWidth, 0, FrameWidth, FrameHeight),
                                    PixelFormat.Format32bppPArgb);
                        }
                    }
                }
                CompanionArt art = new CompanionArt(clips, durations, available, externalDirectory ?? "", resourceLoader);
                art.ApplyExternalOverrides();
                art.ReleaseNonResident();
                return art;
            }
            catch
            {
                DisposeFrames(clips);
                throw;
            }
        }

        internal string ReloadExternal()
        {
            lock (_sync)
            {
                if (_disposed) throw new ObjectDisposedException("CompanionArt");
                CompanionArt replacement = Load(_externalDirectory, _resourceLoader);
                Bitmap[][] oldFrames = _frames;
                _frames = replacement._frames;
                _durations = replacement._durations;
                _available = replacement._available;
                _builtInDurations = replacement._builtInDurations;
                _builtInAvailable = replacement._builtInAvailable;
                _externalOverrides = replacement._externalOverrides;
                _externalPaths = replacement._externalPaths;
                ExternalActionCount = replacement.ExternalActionCount;
                ExternalErrorCount = replacement.ExternalErrorCount;
                ExternalSkippedCount = replacement.ExternalSkippedCount;
                replacement._frames = null;
                DisposeFrames(oldFrames);
                return ExternalSummary;
            }
        }

        internal static string EnsureExternalDirectory() { return EnsureExternalDirectory(DefaultExternalDirectory); }

        internal static string EnsureExternalDirectory(string directory)
        {
            Directory.CreateDirectory(directory);
            string guidePath = Path.Combine(directory, "README.txt");
            if (!File.Exists(guidePath))
            {
                Assembly assembly = typeof(CompanionArt).Assembly;
                using (Stream stream = assembly.GetManifestResourceStream("ChinaClock.Companion.REPLACE_GUIDE.txt"))
                {
                    if (stream == null) throw new InvalidOperationException("Missing companion replacement guide");
                    using (FileStream output = new FileStream(guidePath, FileMode.CreateNew, FileAccess.Write, FileShare.Read))
                        stream.CopyTo(output);
                }
            }
            return directory;
        }

        private void ApplyExternalOverrides()
        {
            ExternalActionCount = ExternalErrorCount = ExternalSkippedCount = 0;
            if (_externalDirectory.Length == 0) return;
            string manifestPath = Path.Combine(_externalDirectory, "manifest.json");
            if (!File.Exists(manifestPath)) return;
            Dictionary<string, object> animations;
            try
            {
                if (new FileInfo(manifestPath).Length > MaxExternalManifestBytes) throw new InvalidDataException();
                using (StreamReader reader = new StreamReader(manifestPath, Encoding.UTF8, true))
                    animations = Json.Obj(Json.Val(Json.Obj(Json.Parse(reader.ReadToEnd())), "animations"));
                if (animations == null) throw new InvalidDataException();
            }
            catch
            {
                ExternalErrorCount = 1;
                return;
            }

            for (int action = 0; action < Names.Length; action++)
            {
                if (!animations.ContainsKey(Names[action])) continue;
                Bitmap[] replacement = null;
                try
                {
                    Dictionary<string, object> item = Json.Obj(Json.Val(animations, Names[action]));
                    if (item == null) throw new InvalidDataException();
                    object enabled = Json.Val(item, "enabled");
                    if (enabled != null && !(enabled is bool)) throw new InvalidDataException();
                    if (enabled is bool && !(bool)enabled)
                    {
                        if (action == (int)CompanionAction.Idle) throw new InvalidDataException();
                        if (_frames[action] != null)
                            foreach (Bitmap image in _frames[action]) if (image != null) image.Dispose();
                        _frames[action] = null;
                        _durations[action] = null;
                        _available[action] = false;
                        _externalOverrides[action] = false;
                        _externalPaths[action] = null;
                        ExternalSkippedCount++;
                        continue;
                    }
                    int[] timing = ReadDurations(item, 0);
                    List<object> paths = Json.Arr(Json.Val(item, "frames"));
                    if (paths == null || paths.Count != timing.Length) throw new InvalidDataException();
                    string[] savedPaths = new string[paths.Count];
                    for (int frame = 0; frame < paths.Count; frame++)
                    {
                        savedPaths[frame] = paths[frame] as string;
                        ValidateExternalFrameHeader(savedPaths[frame]);
                    }
                    // 非核心动作先只验证清单、路径、大小和 PNG 尺寸头；首次使用时才完整解码。
                    if (IsResident((CompanionAction)action))
                    {
                        replacement = new Bitmap[timing.Length];
                        for (int frame = 0; frame < paths.Count; frame++)
                            replacement[frame] = LoadExternalFrame(savedPaths[frame]);
                    }
                    if (_frames[action] != null)
                        foreach (Bitmap image in _frames[action]) if (image != null) image.Dispose();
                    _frames[action] = replacement;
                    _durations[action] = timing;
                    _available[action] = true;
                    _externalOverrides[action] = true;
                    _externalPaths[action] = savedPaths;
                    replacement = null;
                    ExternalActionCount++;
                }
                catch { ExternalErrorCount++; }
                finally
                {
                    if (replacement != null) foreach (Bitmap image in replacement) if (image != null) image.Dispose();
                }
            }
        }

        private void ValidateExternalFrameHeader(string relative)
        {
            string path = SafeExternalPath(relative);
            if (!string.Equals(Path.GetExtension(path), ".png", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException();
            FileInfo info = new FileInfo(path);
            if (!info.Exists || info.Length < 24 || info.Length > MaxExternalPngBytes) throw new InvalidDataException();
            byte[] header = new byte[24];
            using (FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                int offset = 0;
                while (offset < header.Length)
                {
                    int read = stream.Read(header, offset, header.Length - offset);
                    if (read == 0) throw new InvalidDataException();
                    offset += read;
                }
            }
            byte[] signature = { 137, 80, 78, 71, 13, 10, 26, 10 };
            for (int i = 0; i < signature.Length; i++) if (header[i] != signature[i]) throw new InvalidDataException();
            if (header[12] != 73 || header[13] != 72 || header[14] != 68 || header[15] != 82
                || ReadBigEndian(header, 16) != ExternalSourceWidth
                || ReadBigEndian(header, 20) != ExternalSourceHeight) throw new InvalidDataException();
        }

        private static int ReadBigEndian(byte[] bytes, int offset)
        {
            return (bytes[offset] << 24) | (bytes[offset + 1] << 16)
                | (bytes[offset + 2] << 8) | bytes[offset + 3];
        }

        private Bitmap LoadExternalFrame(string relative)
        {
            string path = SafeExternalPath(relative);
            if (!string.Equals(Path.GetExtension(path), ".png", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException();
            FileInfo info = new FileInfo(path);
            if (!info.Exists || info.Length <= 0 || info.Length > MaxExternalPngBytes) throw new InvalidDataException();
            using (FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (Bitmap source = new Bitmap(stream))
            {
                if (source.Width != ExternalSourceWidth || source.Height != ExternalSourceHeight)
                    throw new InvalidDataException();
                Bitmap normalized = new Bitmap(FrameWidth, FrameHeight, PixelFormat.Format32bppArgb);
                try
                {
                    using (Graphics g = Graphics.FromImage(normalized))
                    {
                        g.Clear(Color.Transparent);
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        g.CompositingMode = CompositingMode.SourceCopy;
                        g.DrawImage(source, new Rectangle(0, 0, FrameWidth, FrameHeight),
                            0, 0, source.Width, source.Height, GraphicsUnit.Pixel);
                    }
                    ValidateNormalizedFrame(normalized);
                    return normalized;
                }
                catch { normalized.Dispose(); throw; }
            }
        }

        private string SafeExternalPath(string relative)
        {
            if (string.IsNullOrEmpty(relative) || Path.IsPathRooted(relative)) throw new InvalidDataException();
            string root = Path.GetFullPath(_externalDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string full = Path.GetFullPath(Path.Combine(root + Path.DirectorySeparatorChar, relative));
            if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException();
            return full;
        }

        private static void ValidateNormalizedFrame(Bitmap bitmap)
        {
            if (bitmap.GetPixel(0, 0).A != 0 || bitmap.GetPixel(bitmap.Width - 1, 0).A != 0
                || bitmap.GetPixel(0, bitmap.Height - 1).A != 0
                || bitmap.GetPixel(bitmap.Width - 1, bitmap.Height - 1).A != 0) throw new InvalidDataException();
            Rectangle bounds = new Rectangle(0, 0, bitmap.Width, bitmap.Height);
            BitmapData data = bitmap.LockBits(bounds, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                byte[] pixels = new byte[data.Stride * data.Height];
                Marshal.Copy(data.Scan0, pixels, 0, pixels.Length);
                for (int i = 3; i < pixels.Length; i += 4) if (pixels[i] != 0) return;
                throw new InvalidDataException();
            }
            finally { bitmap.UnlockBits(data); }
        }

        private static int[] ReadDurations(Dictionary<string, object> item, int expectedCount)
        {
            List<object> values = Json.Arr(Json.Val(item, "frameDurationsMs"));
            if (values == null || values.Count == 0 || values.Count > 32
                || (expectedCount > 0 && values.Count != expectedCount)) throw new InvalidDataException();
            int[] result = new int[values.Count];
            for (int i = 0; i < values.Count; i++)
            {
                if (!(values[i] is double)) throw new InvalidDataException();
                double value = (double)values[i];
                if (value < 50 || value > 60000 || value != Math.Floor(value)) throw new InvalidDataException();
                result[i] = (int)value;
            }
            return result;
        }

        private static bool IsResident(CompanionAction action)
        {
            return action == CompanionAction.Idle || action == CompanionAction.Working
                || action == CompanionAction.Warning;
        }

        internal bool IsAvailable(CompanionAction action)
        {
            int index = (int)action;
            return !_disposed && index >= 0 && index < _available.Length && _available[index];
        }

        internal bool UsesExternalOverride(CompanionAction action)
        {
            int index = (int)action;
            return !_disposed && index >= 0 && index < _externalOverrides.Length && _externalOverrides[index];
        }

        internal bool TryLoad(CompanionAction action)
        {
            int actionIndex = (int)action;
            Bitmap[][] cachedFrames = _frames;
            // 已缓存帧不进入加载锁；后台解码其他动作时，UI 仍能持续读取当前动画。
            if (!_disposed && cachedFrames != null && actionIndex >= 0 && actionIndex < cachedFrames.Length
                && cachedFrames[actionIndex] != null) return true;
            lock (_sync)
            {
                int index = (int)action;
                if (_disposed || !IsAvailable(action)) return false;
                if (_frames[index] != null) return true;
                Bitmap[] loaded = null;
                try
                {
                    int count = _durations[index].Length;
                    loaded = new Bitmap[count];
                    if (_externalOverrides[index])
                    {
                        if (_externalPaths[index] == null || _externalPaths[index].Length != count)
                            throw new InvalidDataException();
                        for (int frame = 0; frame < count; frame++)
                            loaded[frame] = LoadExternalFrame(_externalPaths[index][frame]);
                    }
                    else
                    {
                        string resource = "ChinaClock.Companion." + Names[index] + ".png";
                        using (Stream stream = _resourceLoader(resource))
                        {
                            if (stream == null) throw new InvalidDataException();
                            using (Bitmap strip = new Bitmap(stream))
                            {
                                if (strip.Height != FrameHeight || strip.Width != FrameWidth * count)
                                    throw new InvalidDataException();
                                for (int frame = 0; frame < count; frame++)
                                    loaded[frame] = strip.Clone(new Rectangle(frame * FrameWidth, 0,
                                        FrameWidth, FrameHeight), PixelFormat.Format32bppPArgb);
                            }
                        }
                    }
                    _frames[index] = loaded;
                    return true;
                }
                catch
                {
                    if (loaded != null) foreach (Bitmap image in loaded) if (image != null) image.Dispose();
                    if (_externalOverrides[index])
                    {
                        // 首次完整解码仍可能发现像素级问题；释放半成品并恢复该动作的内置基线。
                        _externalOverrides[index] = false;
                        _externalPaths[index] = null;
                        if (ExternalActionCount > 0) ExternalActionCount--;
                        ExternalErrorCount++;
                        _durations[index] = _builtInDurations[index];
                        _available[index] = _builtInAvailable[index];
                        if (_available[index]) return TryLoad(action);
                        return false;
                    }
                    _available[index] = false;
                    return false;
                }
            }
        }

        internal void Release(CompanionAction action)
        {
            lock (_sync)
            {
                int index = (int)action;
                if (_disposed || IsResident(action) || index < 0 || index >= _frames.Length || _frames[index] == null) return;
                foreach (Bitmap image in _frames[index]) if (image != null) image.Dispose();
                _frames[index] = null;
            }
        }

        // 后台逐组解码；播放过程中不再释放，避免下一次互动再次阻塞 UI 线程。
        // 210 个内置工作帧约占 79 MiB 像素内存，换取所有动作切换时零解码停顿。
        internal void Prewarm()
        {
            for (int action = 0; action < Names.Length; action++)
            {
                if (_disposed) return;
                TryLoad((CompanionAction)action);
            }
        }

        private void ReleaseNonResident()
        {
            for (int action = 0; action < Names.Length; action++) Release((CompanionAction)action);
        }

        internal int FrameCount(CompanionAction action)
        {
            return TryLoad(action) ? _frames[(int)action].Length : 0;
        }
        internal int Duration(CompanionAction action, int frame)
        {
            if (!TryLoad(action)) throw new InvalidDataException("Companion action is unavailable: " + action);
            return _durations[(int)action][frame];
        }
        internal Bitmap Frame(CompanionAction action, int frame)
        {
            if (!TryLoad(action)) throw new InvalidDataException("Companion action is unavailable: " + action);
            return _frames[(int)action][frame];
        }

        // 等比缩放并贴齐画布底部：切换窗口尺寸或动作时脚底不会上下跳动。
        internal static Rectangle Fit(Rectangle canvas, int imageWidth, int imageHeight)
        {
            if (imageWidth <= 0 || imageHeight <= 0) return Rectangle.Empty;
            double scale = Math.Min(canvas.Width / (double)imageWidth, canvas.Height / (double)imageHeight);
            int width = Math.Max(1, (int)Math.Round(imageWidth * scale));
            int height = Math.Max(1, (int)Math.Round(imageHeight * scale));
            return new Rectangle(canvas.X + (canvas.Width - width) / 2,
                canvas.Bottom - height, width, height);
        }

        private static void DisposeFrames(Bitmap[][] frames)
        {
            if (frames == null) return;
            foreach (Bitmap[] clip in frames)
            {
                if (clip == null) continue;
                foreach (Bitmap frame in clip) if (frame != null) frame.Dispose();
            }
        }

        public void Dispose()
        {
            lock (_sync)
            {
                if (_disposed) return;
                _disposed = true;
                DisposeFrames(_frames);
                _frames = null;
            }
        }
    }

    // 纯状态机：刷新优先；单次互动结束后回落到当前警告或待机。
    internal sealed class CompanionPlayback
    {
        private const int WarningRestMs = 4000;
        private readonly CompanionArt _art;
        private bool _refreshing, _warning, _dragging, _sleeping;
        private CompanionAction? _pendingOnce;

        internal CompanionPlayback(CompanionArt art)
        {
            _art = art;
            Action = CompanionAction.Idle;
            NextAtUtcTicks = DateTime.UtcNow.Ticks + art.Duration(Action, 0) * TimeSpan.TicksPerMillisecond;
        }

        internal CompanionAction Action { get; private set; }
        internal int FrameIndex { get; private set; }
        internal long NextAtUtcTicks { get; private set; }
        internal Bitmap CurrentFrame { get { return _art.Frame(Action, FrameIndex); } }
        internal bool IsPlayingOnce { get { return IsOneShot(Action); } }

        internal static bool IsOneShot(CompanionAction action)
        {
            return action != CompanionAction.Idle && action != CompanionAction.Working
                && action != CompanionAction.Warning && action != CompanionAction.Drag
                && action != CompanionAction.Sleep;
        }

        internal bool PlayOnce(CompanionAction action, long nowTicks)
        {
            if (!IsOneShot(action)) throw new ArgumentException("A one-shot companion action is required.", "action");
            if (!_art.TryLoad(action)) return false;
            if (_dragging)
            {
                _pendingOnce = action;
                return true;
            }
            SetAction(action, nowTicks);
            return true;
        }

        internal void SetDragging(bool dragging, long nowTicks)
        {
            if (_dragging == dragging) return;
            _dragging = dragging;
            if (dragging)
            {
                _sleeping = false;
                SetAction(CompanionAction.Drag, nowTicks);
            }
            else Sync(_refreshing, _warning, nowTicks);
        }

        internal void SetSleeping(bool sleeping, long nowTicks)
        {
            if (_sleeping == sleeping) return;
            _sleeping = sleeping;
            Sync(_refreshing, _warning, nowTicks);
        }

        internal void Sync(bool refreshing, bool warning, long nowTicks)
        {
            _refreshing = refreshing;
            _warning = warning;
            if (_dragging)
            {
                if (Action != CompanionAction.Drag) SetAction(CompanionAction.Drag, nowTicks);
                return;
            }
            if (refreshing)
            {
                CompanionAction active = _art.IsAvailable(CompanionAction.Working)
                    ? CompanionAction.Working : CompanionAction.Idle;
                if (Action != active) SetAction(active, nowTicks);
                return;
            }
            if (IsPlayingOnce) return;
            if (_pendingOnce.HasValue)
            {
                CompanionAction pending = _pendingOnce.Value;
                _pendingOnce = null;
                if (_art.TryLoad(pending))
                {
                    SetAction(pending, nowTicks);
                    return;
                }
            }
            CompanionAction next = warning && _art.IsAvailable(CompanionAction.Warning)
                ? CompanionAction.Warning
                : (_sleeping && _art.IsAvailable(CompanionAction.Sleep) ? CompanionAction.Sleep : CompanionAction.Idle);
            if (Action != next) SetAction(next, nowTicks);
        }

        internal bool Advance(long nowTicks)
        {
            if (nowTicks < NextAtUtcTicks) return false;
            long frameDueTicks = NextAtUtcTicks;
            if (IsPlayingOnce && FrameIndex == _art.FrameCount(Action) - 1)
            {
                SetAction(RestingAction(), nowTicks);
                return true;
            }
            if (Action == CompanionAction.Warning && FrameIndex == _art.FrameCount(Action) - 1)
            {
                // 末帧休息后重新播放，让低额度状态仍有生命感；长停驻期间不制造无效重绘。
                FrameIndex = 0;
                NextAtUtcTicks = StableNextAt(frameDueTicks, nowTicks, _art.Duration(Action, 0));
                return true;
            }
            FrameIndex = (FrameIndex + 1) % _art.FrameCount(Action);
            long duration = _art.Duration(Action, FrameIndex);
            if (Action == CompanionAction.Warning && FrameIndex == _art.FrameCount(Action) - 1)
                duration = Math.Max(duration, WarningRestMs);
            // 以原计划时间而不是迟到的 Tick 时间排下一帧，避免 UI 偶发卡顿时误差逐帧累积。
            NextAtUtcTicks = StableNextAt(frameDueTicks, nowTicks, (int)duration);
            return true;
        }

        private static long StableNextAt(long frameDueTicks, long nowTicks, int durationMs)
        {
            long durationTicks = durationMs * TimeSpan.TicksPerMillisecond;
            long next = frameDueTicks + durationTicks;
            // 系统休眠或长时间阻塞后不强追整段历史帧，从当前帧重新建立节奏。
            if (nowTicks - next > TimeSpan.TicksPerSecond) next = nowTicks + durationTicks;
            return next;
        }

        internal int NextDelay(long nowTicks)
        {
            long left = NextAtUtcTicks - nowTicks;
            return Math.Max(15, (int)Math.Ceiling(left / (double)TimeSpan.TicksPerMillisecond));
        }

        internal void Reset(long nowTicks)
        {
            _dragging = _sleeping = false;
            _pendingOnce = null;
            SetAction(CompanionAction.Idle, nowTicks);
        }

        private CompanionAction RestingAction()
        {
            if (_dragging) return CompanionAction.Drag;
            if (_refreshing && _art.IsAvailable(CompanionAction.Working)) return CompanionAction.Working;
            if (_warning && _art.IsAvailable(CompanionAction.Warning)) return CompanionAction.Warning;
            if (_sleeping && _art.IsAvailable(CompanionAction.Sleep)) return CompanionAction.Sleep;
            return CompanionAction.Idle;
        }

        private void SetAction(CompanionAction action, long nowTicks)
        {
            if (!_art.TryLoad(action)) action = CompanionAction.Idle;
            if (!_art.TryLoad(CompanionAction.Idle)) throw new InvalidDataException("Required companion idle is unavailable.");
            Action = action;
            FrameIndex = 0;
            NextAtUtcTicks = nowTicks + _art.Duration(action, 0) * TimeSpan.TicksPerMillisecond;
        }
    }

    // 23:00–次日 02:00 为同一个“夜晚”，跨午夜不重复；保存夜晚日期避免重启后打扰。
    internal sealed class CompanionCareScheduler
    {
        private DateTime _lastNight = DateTime.MinValue;

        internal CompanionCareScheduler(string savedNight)
        {
            DateTime parsed;
            if (DateTime.TryParseExact(savedNight, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out parsed)) _lastNight = parsed.Date;
        }

        internal bool TryGetNightReminder(DateTime localNow, out string nightKey)
        {
            nightKey = "";
            if (localNow.Hour < 23 && localNow.Hour >= 2) return false;
            DateTime night = localNow.Hour < 2 ? localNow.Date.AddDays(-1) : localNow.Date;
            if (night == _lastNight) return false;
            _lastNight = night;
            nightKey = night.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            return true;
        }
    }

    internal sealed class CompanionAmbientScheduler
    {
        private static readonly CompanionAction[] AmbientActions =
        {
            CompanionAction.Sit, CompanionAction.Lean, CompanionAction.Hair
        };
        private readonly DateTime _createdUtc;
        private DateTime _nextAmbientUtc;
        private DateTime _lastPeekUtc = DateTime.MinValue;
        private int _nextAmbientIndex;

        internal CompanionAmbientScheduler(DateTime utcNow)
        {
            _createdUtc = utcNow;
            // 让人物在启动后不久就表现出生命力，之后仍以低频率穿插小动作。
            _nextAmbientUtc = utcNow.AddSeconds(30);
        }

        internal bool TryGetAmbient(DateTime utcNow, Func<CompanionAction, bool> available,
            out CompanionAction action)
        {
            action = CompanionAction.Idle;
            if (utcNow < _nextAmbientUtc) return false;
            for (int i = 0; i < AmbientActions.Length; i++)
            {
                CompanionAction candidate = AmbientActions[_nextAmbientIndex % AmbientActions.Length];
                _nextAmbientIndex = (_nextAmbientIndex + 1) % AmbientActions.Length;
                if (!available(candidate)) continue;
                action = candidate;
                _nextAmbientUtc = utcNow.AddSeconds(75);
                return true;
            }
            _nextAmbientUtc = utcNow.AddMinutes(1);
            return false;
        }

        internal bool TryPeek(DateTime utcNow)
        {
            if (_lastPeekUtc != DateTime.MinValue && utcNow - _lastPeekUtc < TimeSpan.FromSeconds(45)) return false;
            _lastPeekUtc = utcNow;
            return true;
        }

        internal bool ShouldSleep(DateTime localNow, DateTime utcNow, DateTime lastInteractionUtc)
        {
            return localNow.Hour < 6 && utcNow >= _createdUtc
                && utcNow - lastInteractionUtc >= TimeSpan.FromMinutes(10);
        }
    }
}
