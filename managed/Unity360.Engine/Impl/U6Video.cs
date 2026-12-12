using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Video;

namespace Unity360.Engine
{
    /// <summary>
    /// VideoPlayer: clip, play state and time (in the player's time update mode), so scripts that
    /// wait for a clip's end see it end. Frames come from the clip's converted frames (tools/convert_video.py:
    /// GameData/video/key.v360, LZ4 RGBA frames read as they are shown, the file kept open while it plays) into a
    /// runtime texture of the player's own, which hosts draw wherever its target render texture is drawn
    /// (FrameFor); its sound (GameData/audio/key.ogg) plays from the start as a 2D voice at SetDirectAudioVolume's
    /// volume. CloverPit's logo intros were black screens (rp07).
    /// A URL source (Cult of the Lamb's StreamingAssets/MMVideoPlayer/Videos/*.mp4) plays its converted frames under the
    /// key url_&lt;file name&gt;, its length the converted file's (an unconverted one ends at once, logged). The
    /// player's events reach the scripts as Unity's native code raises them, a frame later: prepareCompleted after
    /// Prepare, started when playback begins, loopPointReached at each end (and each loop).
    /// </summary>
    public sealed class NVideoPlayer : NComponent
    {
        public static readonly List<NVideoPlayer> All = new List<NVideoPlayer>();
        public VideoClip Clip;
        public RenderTexture Target;
        public bool PlayOnAwake, Looping, Playing, Paused, Prepared;
        public double Time;
        public float Speed = 1f;
        public VideoRenderMode RenderMode;
        /// <summary>
        /// The camera plane modes (CameraFarPlane, CameraNearPlane): the camera the frames are drawn on, behind everything it
        /// draws or in front, at CameraAlpha, fitted by Aspect (RenderList.VideoPlanes). Cult of the Lamb's MMVideoPlayer
        /// plays its videos (the Devolver logo) on its own camera's far plane: drawn only into a render texture before, the
        /// screen stayed the camera's black (round 8).
        /// </summary>
        public Camera TargetCamera;
        public float CameraAlpha = 1f;
        public VideoAspectRatio Aspect = VideoAspectRatio.FitHorizontally;
        public VideoTimeUpdateMode TimeMode = VideoTimeUpdateMode.GameTime;
        public VideoSource Source = VideoSource.VideoClip;
        public string Url = "";
        bool preparePending, startPending;

        public override void Load(ChobObject co, SceneBuild b)
        {
            var t = co.Tree;
            Clip = b.Resolve(Tree.Ptr(t, "m_VideoClip")) as VideoClip;
            Target = b.Resolve(Tree.Ptr(t, "m_TargetTexture")) as RenderTexture;
            PlayOnAwake = Tree.Bool(t, "m_PlayOnAwake", true);
            Looping = Tree.Bool(t, "m_Looping");
            Speed = Tree.Float(t, "m_PlaybackSpeed", 1f);
            RenderMode = (VideoRenderMode)Tree.Int(t, "m_RenderMode", 2);
            TargetCamera = b.Resolve(Tree.Ptr(t, "m_TargetCamera")) as Camera;
            CameraAlpha = Tree.Float(t, "m_TargetCameraAlpha", 1f);
            Aspect = (VideoAspectRatio)Tree.Int(t, "m_AspectRatio", 2);
            TimeMode = (VideoTimeUpdateMode)Tree.Int(t, "m_TimeUpdateMode", 2);
            Source = (VideoSource)Tree.Int(t, "m_DataSource", 0);
            Url = Tree.Str(t, "m_Url");
            AudioOutputMode = (int)Tree.Int(t, "m_AudioOutputMode", 2);
            var mutes = Tree.List(t, "m_DirectAudioMutes");
            DirectMute = mutes.Count > 0 && mutes[0] is bool m && m;
            var tracks = Tree.List(t, "m_EnabledAudioTracks");
            TrackEnabled = tracks.Count == 0 || !(tracks[0] is bool e) || e;
            var targets = Tree.List(t, "m_TargetAudioSources");
            TargetAudio = targets.Count > 0 && targets[0] is PPtr tp ? b.Resolve(tp) as AudioSource : null;
            // A prefab asset's player isn't stepped (Activated registers its copies): listed, its TargetAudio kept the
            // whole prefab through AssetUnload's pass (the Achievements Menu and Roadmap Overlay the game let go, round 7)
            if (!(GameObject?.IsAsset ?? false) && !All.Contains(this)) All.Add(this);
        }

        public override void CopyFrom(NComponent src, Dictionary<NObject, NObject> map)
        {
            var s = (NVideoPlayer)src;
            Clip = s.Clip; Target = s.Target; PlayOnAwake = s.PlayOnAwake; Looping = s.Looping; Speed = s.Speed; RenderMode = s.RenderMode; TimeMode = s.TimeMode;
            Source = s.Source; Url = s.Url;
            AudioOutputMode = s.AudioOutputMode; DirectMute = s.DirectMute; TrackEnabled = s.TrackEnabled; AudioVolume = s.AudioVolume;
            TargetAudio = s.TargetAudio != null && map.TryGetValue(Objects.Of(s.TargetAudio), out var to) ? to.Managed as AudioSource : s.TargetAudio;
            TargetCamera = s.TargetCamera != null && map.TryGetValue(Objects.Of(s.TargetCamera), out var tc) ? tc.Managed as Camera : s.TargetCamera;
            CameraAlpha = s.CameraAlpha; Aspect = s.Aspect;
        }

        public override void Added() { if (!(GameObject?.IsAsset ?? false) && !All.Contains(this)) All.Add(this); }
        public override void Removed() { All.Remove(this); }

        public override void Activated(bool on)
        {
            // Instantiated copies are registered here, as animators and colliders are (Instantiate calls no Added): Cult's
            // MMVideoPlayer instance played its splash clip on a copy nothing stepped, and the boot waited for its end
            if (on && !All.Contains(this)) All.Add(this);
            if (on && PlayOnAwake && !Playing) Play();
            if (!on) { Playing = false; Paused = false; Time = 0; StopFrames(); }
        }

        bool HasContent => Source == VideoSource.Url ? !string.IsNullOrEmpty(Url) : Clip != null;

        public void Play()
        {
            if (!HasContent) return;
            Prepared = true;
            bool was = Playing;
            Playing = true;
            Paused = false;
            if (!was) { StartFrames(); startPending = true; }
        }

        public void Prepare()
        {
            if (!HasContent) return;
            Prepared = true;
            preparePending = true;
        }

        /// <summary>The script-side VideoPlayer's event (VideoPlayer.Invoke*Callback_Internal, as the native player calls them).</summary>
        void Raise(Action<VideoPlayer> invoke, string what)
        {
            if (!(Managed is VideoPlayer vp)) return;
            try { invoke(vp); }
            catch (Exception e) { Exceptions.Report(e, null, "VideoPlayer." + what); }
        }

        // ---- frames and sound ----
        sealed class Frames
        {
            public IVideoDecoder Dec;
            public int W, H, N;
            public double Fps;
            public byte[] Pixels;
            public Texture2D Tex;
            public int Shown = -1, Version;
        }
        Frames frames;
        public float AudioVolume = 1f;
        /// <summary>VideoAudioOutputMode (0 none, 1 an AudioSource, 2 direct, 3 API only), the direct track's mute, the
        /// AudioSource mode's source, the first track enabled: Cult's splash player is set to none (FMOD plays its sound).</summary>
        public int AudioOutputMode = 2;
        public bool DirectMute, TrackEnabled = true;
        public AudioSource TargetAudio;
        public override object LetGoForUnload()
        {
            if (TargetAudio == null && TargetCamera == null) return null;
            var held = new object[] { TargetAudio, TargetCamera };
            TargetAudio = null; TargetCamera = null;
            return held;
        }
        public override void TakeBack(object held)
        {
            if (!(held is object[] h)) return;
            if (TargetAudio == null) TargetAudio = h[0] as AudioSource;
            if (TargetCamera == null) TargetCamera = h[1] as Camera;
        }
        /// <summary>The frame texture shown now (a camera plane mode's), or null.</summary>
        public Texture FrameTexture => frames != null && frames.Shown >= 0 ? frames.Tex : null;
        NAudioSource soundSource, playingOn;
        string playingKey;

        /// <summary>The converted frames' key: a URL's file name (url_&lt;name&gt;), else the clip's object.</summary>
        string Key() => Source == VideoSource.Url ? UrlKey(Url) : KeyOf(Clip);

        public static string UrlKey(string url)
        {
            if (string.IsNullOrEmpty(url)) return null;
            var n = System.IO.Path.GetFileNameWithoutExtension(url.Replace('\\', '/'));
            var sb = new System.Text.StringBuilder("url_");
            foreach (char ch in n) sb.Append(char.IsLetterOrDigit(ch) || ch == '-' || ch == '_' ? ch : '_');
            return sb.ToString();
        }

        /// <summary>A URL video's length: its converted frames' (0 when not converted: it ends at once).</summary>
        double urlLength;
        public double LengthNow => Source == VideoSource.Url ? urlLength : Length(Clip);

        static string KeyOf(VideoClip c)
        {
            var src = (Objects.Of(c) as NAsset)?.Source;
            if (src == null) return null;
            string k = src.File.Path.Replace('/', '_');
            if (k.EndsWith(".chob")) k = k.Substring(0, k.Length - 5);
            return k + "_" + IdText.Of(src.PathId);
        }

        void StartFrames()
        {
            StopFrames();
            string key = Key();
            urlLength = 0;
            if (key == null || AssetDb.Root == null) return;
            string fn = System.IO.Path.Combine(AssetDb.Root, "video", key + ".m360");
            // the staged folder's name for a key past FATX's 42 characters (the converted data keeps the whole name)
            if (!System.IO.File.Exists(fn)) fn = System.IO.Path.Combine(AssetDb.Root, "video", AssetDb.DriveName(key, ".m360"));
            string title = Source == VideoSource.Url ? System.IO.Path.GetFileName(Url) : Clip.name;
            try
            {
                var dec = OpenVideo != null && System.IO.File.Exists(fn) ? OpenVideo(fn) : null;
                if (dec == null) { Log.Line("VIDEO " + key + " is not converted: " + title + " ends at once"); return; }
                var fr = new Frames { Dec = dec, W = dec.Width, H = dec.Height, N = dec.Frames, Fps = dec.Fps };
                if (fr.Fps > 0) urlLength = fr.N / fr.Fps;
                fr.Pixels = new byte[fr.W * fr.H * 4];
                fr.Tex = Lifecycle.NewManaged<Texture2D>();   // as the fonts' atlases (no Texture2D creation icall here)
                Objects.Register(fr.Tex, new NAsset(), "Video Frame " + title);
                Icalls.RuntimeTexture(fr.Tex, fr.W, fr.H, (int)TextureFormat.RGBA32);
                frames = fr;
                ShowFrame(0);
            }
            catch (Exception e) { Log.Line("VIDEO " + fn + " not played: " + e.Message); frames = null; }
            // the soundtrack, from the start: 2D on the player's own source (direct), or on its AudioSource
            if (!TrackEnabled || (AudioOutputMode != 1 && AudioOutputMode != 2)) return;
            var clip = new Audio.Clip { Key = key, Name = title, Channels = 2, Frequency = 48000, Stream = true };
            clip.Frames = (long)(LengthNow * 48000);
            if (AudioOutputMode == 1)
            {
                playingOn = TargetAudio != null ? Objects.Of(TargetAudio) as NAudioSource : null;
                if (playingOn == null) return;
            }
            else
            {
                soundSource ??= new NAudioSource();
                soundSource.Volume = AudioVolume;
                soundSource.Mute = DirectMute;
                playingOn = soundSource;
            }
            playingKey = key;
            Audio.PlayVoice(playingOn, clip);
        }

        public void StopFramesPublic() => StopFrames();
        public void SetVolume(float v) { AudioVolume = v; if (soundSource != null) soundSource.Volume = v; }
        public void SetMute(bool m) { DirectMute = m; if (soundSource != null) soundSource.Mute = m; }

        void StopFrames()
        {
            if (frames != null) { try { frames.Dec.Dispose(); } catch { } frames = null; }
            if (playingOn != null) { Audio.StopVoicesOf(playingOn, playingKey); playingOn = null; }
        }

        void ShowFrame(int i)
        {
            var fr = frames;
            if (fr == null || fr.N == 0) return;
            i = Math.Clamp(i, 0, fr.N - 1);
            if (i == fr.Shown) return;
            // the decoder goes on from the frame shown (a frame before it starts the stream over)
            fr.Dec.Frame(i, fr.Pixels);
            fr.Shown = i;
            RuntimePixels.Set(fr.Tex, fr.Pixels, fr.W, fr.H, 4, ++fr.Version);
        }

        /// <summary>A converted video's frames, one at a time (tools/convert_video.py's .m360: MPEG-1 at 640x360).</summary>
        public interface IVideoDecoder : IDisposable
        {
            int Width { get; }
            int Height { get; }
            int Frames { get; }
            double Fps { get; }
            /// <summary>Frame index as RGBA, top row first, into rgba: false when there is no such frame (the last stays).</summary>
            bool Frame(int index, byte[] rgba);
        }

        /// <summary>Opens a converted video (the console host's pl_mpeg; by default an ffmpeg pipe, the PC's check).</summary>
        public static Func<string, IVideoDecoder> OpenVideo = OperatingSystem.IsWasi() ? null : FfmpegVideo.Open;   // (the wasm build: no Process)

        /// <summary>
        /// The PC's decoder: ffmpeg (on PATH) reads the .m360's MPEG-1 stream past its header and pipes RGBA frames, read in
        /// order; a frame before the next one starts ffmpeg over.
        /// </summary>
        sealed class FfmpegVideo : IVideoDecoder
        {
            readonly string path;
            readonly long offset;
            System.Diagnostics.Process proc;
            System.IO.Stream pipe;
            int next;
            public int Width { get; private set; }
            public int Height { get; private set; }
            public int Frames { get; private set; }
            public double Fps { get; private set; }

            FfmpegVideo(string path, long offset) { this.path = path; this.offset = offset; }

            public static IVideoDecoder Open(string path)
            {
                var head = new byte[24];
                using (var f = System.IO.File.OpenRead(path))
                    if (f.Read(head, 0, 24) != 24 || head[0] != (byte)'M' || head[1] != (byte)'3') return null;
                return new FfmpegVideo(path, BitConverter.ToUInt32(head, 20))
                {
                    Width = BitConverter.ToInt32(head, 4), Height = BitConverter.ToInt32(head, 8), Frames = BitConverter.ToInt32(head, 12),
                    Fps = BitConverter.ToInt32(head, 16) / 1000.0,
                };
            }

            void Start()
            {
                Stop();
                var psi = new System.Diagnostics.ProcessStartInfo("ffmpeg")
                {
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = false,
                };
                foreach (var arg in new[] { "-hide_banner", "-loglevel", "error", "-skip_initial_bytes", offset.ToString(), "-f", "mpegvideo", "-i", path,
                                            "-fps_mode", "passthrough", "-f", "rawvideo", "-pix_fmt", "rgba", "pipe:1" })
                    psi.ArgumentList.Add(arg);
                proc = System.Diagnostics.Process.Start(psi);
                pipe = proc.StandardOutput.BaseStream;
                next = 0;
            }

            void Stop()
            {
                if (proc == null) return;
                try { if (!proc.HasExited) proc.Kill(); } catch { }
                proc.Dispose();
                proc = null; pipe = null;
            }

            bool ReadOne(byte[] rgba)
            {
                int got = 0, n = Width * Height * 4;
                while (got < n)
                {
                    int r = pipe.Read(rgba, got, n - got);
                    if (r <= 0) return false;
                    got += r;
                }
                next++;
                return true;
            }

            public bool Frame(int index, byte[] rgba)
            {
                try
                {
                    if (proc == null || index < next) Start();
                    while (next <= index) if (!ReadOne(rgba)) return false;
                    return true;
                }
                catch (Exception e) { Log.Line("VIDEO ffmpeg: " + e.Message); return false; }
            }

            public void Dispose() => Stop();
        }

        /// <summary>The frame texture a playing video shows in rt, its target (hosts draw it in rt's place), or null.</summary>
        public static Texture FrameFor(RenderTexture rt)
        {
            if (rt == null) return null;
            for (int i = 0; i < All.Count; i++)
            {
                var p = All[i];
                if (!p.Destroyed && p.frames != null && ReferenceEquals(p.Target, rt)) return p.frames.Tex;
            }
            return null;
        }

        public static double Length(VideoClip c)
        {
            var src = (Objects.Of(c) as NAsset)?.Source?.Tree;
            double rate = Tree.Float(src, "m_FrameRate", 30f);
            long n = Tree.Int(src, "m_FrameCount", 0);
            return rate > 0 ? n / rate : 0;
        }

        // U360_TRACE_VIDEO=1: each video player's state once a second (source, clip or URL, playing, time, length)
        static readonly bool traceVideo = Environment.GetEnvironmentVariable("U360_TRACE_VIDEO") == "1";

        // A sample of the frame's bytes (every 509th), averaged: 0 for a black frame (the trace's check of the decoder).
        static int PixelMean(byte[] px)
        {
            if (px == null || px.Length == 0) return -1;
            long sum = 0; int n = 0;
            for (int i = 0; i < px.Length; i += 509) { sum += px[i]; n++; }
            return (int)(sum / n);
        }

        public static void StepAll(float scaled, float unscaled)
        {
            if (traceVideo && Clock.FrameCount % 60 == 0)
                foreach (var v in All)
                    Log.Line($"VIDEO {v.GameObject?.Name}: destroyed {v.Destroyed}, source {v.Source}, clip {(v.Clip == null ? "none" : v.Clip.name)}, url '{v.Url}', "
                        + $"playing {v.Playing}, paused {v.Paused}, time {v.Time:0.00} of {v.LengthNow:0.00}, frames {(v.frames == null ? "none" : v.frames.N.ToString())}"
                        + (v.frames == null ? "" : $", shown {v.frames.Shown}, {v.frames.W}x{v.frames.H}, pixel mean {PixelMean(v.frames.Pixels)}"));
            for (int i = 0; i < All.Count; i++)
            {
                var p = All[i];
                if (p.Destroyed) continue;
                if (p.preparePending) { p.preparePending = false; p.Raise(VideoPlayer.InvokePrepareCompletedCallback_Internal, "prepareCompleted"); }
                if (p.Destroyed || !p.Playing || p.Paused || !p.HasContent) continue;
                if (p.startPending) { p.startPending = false; p.Raise(VideoPlayer.InvokeStartedCallback_Internal, "started"); }
                p.Time += (p.TimeMode == VideoTimeUpdateMode.GameTime ? scaled : unscaled) * p.Speed;
                double len = p.LengthNow;
                if (p.Time >= len)
                {
                    if (p.Looping) p.Time = len > 0 ? p.Time % len : 0;
                    else { p.Time = len; p.Playing = false; }
                    p.Raise(VideoPlayer.InvokeLoopPointReachedCallback_Internal, "loopPointReached");
                    if (p.Destroyed || i >= All.Count || All[i] != p) continue;
                }
                if (p.frames != null)
                {
                    try { p.ShowFrame((int)(p.Time * p.frames.Fps)); }
                    catch (Exception e) { Log.Line("VIDEO frame not read: " + e.Message); p.StopFrames(); }
                }
            }
        }
    }

    public static partial class Icalls
    {
        static NVideoPlayer VP(IntPtr p) => Objects.At(p) as NVideoPlayer;
        static VideoClip VC(IntPtr p) => Bind.Obj<VideoClip>(p);

        public static ulong UnityEngine_Video_VideoClip__get_frameCount_Injected(IntPtr self) => (ulong)Tree.Int((Objects.At(self) as NAsset)?.Source?.Tree, "m_FrameCount", 0);
        public static double UnityEngine_Video_VideoClip__get_frameRate_Injected(IntPtr self) => Tree.Float((Objects.At(self) as NAsset)?.Source?.Tree, "m_FrameRate", 30f);
        public static double UnityEngine_Video_VideoClip__get_length_Injected(IntPtr self) => NVideoPlayer.Length(VC(self));
        public static uint UnityEngine_Video_VideoClip__get_width_Injected(IntPtr self) => (uint)Tree.Int((Objects.At(self) as NAsset)?.Source?.Tree, "Width", 0);
        public static uint UnityEngine_Video_VideoClip__get_height_Injected(IntPtr self) => (uint)Tree.Int((Objects.At(self) as NAsset)?.Source?.Tree, "Height", 0);

        public static ushort UnityEngine_Video_VideoPlayer__get_controlledAudioTrackMaxCount() => 64;
        public static VideoSource UnityEngine_Video_VideoPlayer__get_source_Injected(IntPtr self) => VP(self)?.Source ?? VideoSource.VideoClip;
        public static void UnityEngine_Video_VideoPlayer__set_source_Injected(IntPtr self, VideoSource value) { var p = VP(self); if (p != null) p.Source = value; }
        public static VideoTimeUpdateMode UnityEngine_Video_VideoPlayer__get_timeUpdateMode_Injected(IntPtr self) => VP(self)?.TimeMode ?? VideoTimeUpdateMode.GameTime;
        public static void UnityEngine_Video_VideoPlayer__set_timeUpdateMode_Injected(IntPtr self, VideoTimeUpdateMode value) { var p = VP(self); if (p != null) p.TimeMode = value; }
        public static IntPtr UnityEngine_Video_VideoPlayer__get_clip_Injected(IntPtr self) => Objects.Ret(VP(self)?.Clip);
        public static void UnityEngine_Video_VideoPlayer__set_clip_Injected(IntPtr self, IntPtr value) { var p = VP(self); if (p != null) { p.Clip = VC(value); p.Time = 0; if (p.Clip != null) p.Source = VideoSource.VideoClip; } }
        public static VideoRenderMode UnityEngine_Video_VideoPlayer__get_renderMode_Injected(IntPtr self) => VP(self)?.RenderMode ?? VideoRenderMode.RenderTexture;
        public static void UnityEngine_Video_VideoPlayer__set_renderMode_Injected(IntPtr self, VideoRenderMode value) { var p = VP(self); if (p != null) p.RenderMode = value; }
        public static IntPtr UnityEngine_Video_VideoPlayer__get_targetTexture_Injected(IntPtr self) => Objects.Ret(VP(self)?.Target);
        public static void UnityEngine_Video_VideoPlayer__set_targetTexture_Injected(IntPtr self, IntPtr value) { var p = VP(self); if (p != null) p.Target = Bind.Obj<RenderTexture>(value); }
        public static IntPtr UnityEngine_Video_VideoPlayer__get_texture_Injected(IntPtr self) => Objects.Ret(VP(self)?.Target);
        public static void UnityEngine_Video_VideoPlayer__Prepare_Injected(IntPtr self) => VP(self)?.Prepare();
        public static bool UnityEngine_Video_VideoPlayer__get_isPrepared_Injected(IntPtr self) => VP(self)?.Prepared ?? false;
        public static bool UnityEngine_Video_VideoPlayer__get_waitForFirstFrame_Injected(IntPtr self) => true;
        public static void UnityEngine_Video_VideoPlayer__set_waitForFirstFrame_Injected(IntPtr self, bool value) { }
        public static bool UnityEngine_Video_VideoPlayer__get_playOnAwake_Injected(IntPtr self) => VP(self)?.PlayOnAwake ?? false;
        public static void UnityEngine_Video_VideoPlayer__set_playOnAwake_Injected(IntPtr self, bool value) { var p = VP(self); if (p != null) p.PlayOnAwake = value; }
        public static void UnityEngine_Video_VideoPlayer__Play_Injected(IntPtr self) => VP(self)?.Play();
        public static void UnityEngine_Video_VideoPlayer__Pause_Injected(IntPtr self) { var p = VP(self); if (p != null) p.Paused = true; }
        public static void UnityEngine_Video_VideoPlayer__Stop_Injected(IntPtr self) { var p = VP(self); if (p != null) { p.Playing = false; p.Paused = false; p.Time = 0; p.StopFramesPublic(); } }
        public static bool UnityEngine_Video_VideoPlayer__get_isPlaying_Injected(IntPtr self) => VP(self) is NVideoPlayer p && p.Playing && !p.Paused;
        public static bool UnityEngine_Video_VideoPlayer__get_isPaused_Injected(IntPtr self) => VP(self)?.Paused ?? false;
        public static bool UnityEngine_Video_VideoPlayer__get_canSetTime_Injected(IntPtr self) => true;
        public static double UnityEngine_Video_VideoPlayer__get_time_Injected(IntPtr self) => VP(self)?.Time ?? 0;
        public static void UnityEngine_Video_VideoPlayer__set_time_Injected(IntPtr self, double value) { var p = VP(self); if (p != null) p.Time = Math.Max(0, value); }
        public static long UnityEngine_Video_VideoPlayer__get_frame_Injected(IntPtr self)
        {
            var p = VP(self); if (p?.Clip == null) return -1;
            return (long)(p.Time * UnityEngine_Video_VideoClip__get_frameRate_Injected(p.Clip.m_CachedPtr));
        }
        public static void UnityEngine_Video_VideoPlayer__set_frame_Injected(IntPtr self, long value)
        {
            var p = VP(self); if (p?.Clip == null) return;
            double r = UnityEngine_Video_VideoClip__get_frameRate_Injected(p.Clip.m_CachedPtr);
            p.Time = r > 0 ? value / r : 0;
        }
        public static double UnityEngine_Video_VideoPlayer__get_clockTime_Injected(IntPtr self) => VP(self)?.Time ?? 0;
        public static bool UnityEngine_Video_VideoPlayer__get_canStep_Injected(IntPtr self) => false;
        public static bool UnityEngine_Video_VideoPlayer__get_canSetPlaybackSpeed_Injected(IntPtr self) => true;
        public static float UnityEngine_Video_VideoPlayer__get_playbackSpeed_Injected(IntPtr self) => VP(self)?.Speed ?? 1f;
        public static void UnityEngine_Video_VideoPlayer__set_playbackSpeed_Injected(IntPtr self, float value) { var p = VP(self); if (p != null) p.Speed = value; }
        public static bool UnityEngine_Video_VideoPlayer__get_isLooping_Injected(IntPtr self) => VP(self)?.Looping ?? false;
        public static void UnityEngine_Video_VideoPlayer__set_isLooping_Injected(IntPtr self, bool value) { var p = VP(self); if (p != null) p.Looping = value; }
        public static ulong UnityEngine_Video_VideoPlayer__get_frameCount_Injected(IntPtr self) => VP(self)?.Clip is VideoClip c ? UnityEngine_Video_VideoClip__get_frameCount_Injected(c.m_CachedPtr) : 0;
        public static float UnityEngine_Video_VideoPlayer__get_frameRate_Injected(IntPtr self) => VP(self)?.Clip is VideoClip c ? (float)UnityEngine_Video_VideoClip__get_frameRate_Injected(c.m_CachedPtr) : 0;
        public static double UnityEngine_Video_VideoPlayer__get_length_Injected(IntPtr self) => VP(self)?.LengthNow ?? 0;
        public static void UnityEngine_Video_VideoPlayer__SetDirectAudioVolume_Injected(IntPtr self, ushort trackIndex, float volume) { var p = VP(self); if (p != null) p.SetVolume(volume); }
        public static void UnityEngine_Video_VideoPlayer__SetDirectAudioMute_Injected(IntPtr self, ushort trackIndex, bool mute) { VP(self)?.SetMute(mute); }
        static NVideoPlayer VPm(VideoPlayer p) => Objects.Of(p) as NVideoPlayer;
        public static VideoAudioOutputMode UnityEngine_Video_VideoPlayer__get_audioOutputMode(VideoPlayer self) => (VideoAudioOutputMode)(VPm(self)?.AudioOutputMode ?? 2);
        public static void UnityEngine_Video_VideoPlayer__set_audioOutputMode(VideoPlayer self, VideoAudioOutputMode value) { var p = VPm(self); if (p != null) p.AudioOutputMode = (int)value; }
        public static bool UnityEngine_Video_VideoPlayer__GetDirectAudioMute(VideoPlayer self, ushort trackIndex) => VPm(self)?.DirectMute ?? false;
        public static float UnityEngine_Video_VideoPlayer__GetDirectAudioVolume(VideoPlayer self, ushort trackIndex) => VPm(self)?.AudioVolume ?? 1f;
        public static AudioSource UnityEngine_Video_VideoPlayer__GetTargetAudioSource(VideoPlayer self, ushort trackIndex) => VPm(self)?.TargetAudio;
        public static void UnityEngine_Video_VideoPlayer__SetTargetAudioSource(VideoPlayer self, ushort trackIndex, AudioSource source) { var p = VPm(self); if (p != null) p.TargetAudio = source; }
        public static void UnityEngine_Video_VideoPlayer__EnableAudioTrack(VideoPlayer self, ushort trackIndex, bool enabled) { var p = VPm(self); if (p != null && trackIndex == 0) p.TrackEnabled = enabled; }
        public static bool UnityEngine_Video_VideoPlayer__IsAudioTrackEnabled(VideoPlayer self, ushort trackIndex) => trackIndex == 0 && (VPm(self)?.TrackEnabled ?? false);
    }
}
