using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Unity360.Engine.Fmod;
using FM = FMOD;
using FS = FMOD.Studio;

namespace Unity360.Engine.Fmod
{
    /// <summary>An event instance (Studio::EventInstance): its program while it plays, and what the game set on it.</summary>
    sealed class FInstance
    {
        public IntPtr Handle;
        public FEvent Def;
        public FPlayer Root;
        public FS.PLAYBACK_STATE State = FS.PLAYBACK_STATE.STOPPED;
        public float Volume = 1f, Pitch = 1f, Gain3D = 1f, Pan, Distance;
        public int Priority = 128;
        public bool Paused, VoicesPaused, Released, Has3D;
        public FM.ATTRIBUTES_3D Attr;
        public FS.EVENT_CALLBACK Callback;
        public FS.EVENT_CALLBACK_TYPE Mask;
        public IntPtr UserData;
        public uint ListenerMask = 0xFFFFFFFF;
        public float MinDistance = -1f, MaxDistance = -1f;
        public double StartedAt, PendingSeek = -1;
        public readonly Dictionary<string, float> Params = new Dictionary<string, float>();

        public void MarkerPassed(string name, double at) => FmodStudio.Marker(this, name, at);
    }

    /// <summary>A mixer bus's state as the game sets it (Studio::Bus): volume, pause, mute.</summary>
    sealed class FBusState
    {
        public string Id, Path;
        public IntPtr Handle;
        public float Volume = 1f;
        public bool Paused, Mute;
    }

    sealed class FDesc
    {
        public FEvent Ev;
        public IntPtr Handle;
        public FS.EVENT_CALLBACK Callback;
        public FS.EVENT_CALLBACK_TYPE Mask;
        public IntPtr UserData;
    }

    sealed class FBankHandle
    {
        public string Name;
        /// <summary>Its program, parsed when first asked for (FmodStudio.LoadBank); null for a bank without events of its
        /// own (the strings bank).</summary>
        public FBank Data { get { if (File != null) FmodStudio.Parse(this); return data; } }
        internal FBank data;
        internal string File;    // the program not parsed yet
        public IntPtr Handle;
        public IntPtr UserData;
    }

    sealed class FVca { public string Id, Path; public IntPtr Handle; public float Volume = 1f; }

    /// <summary>
    /// The FMOD Studio system the game's FMODUnity talks to, played by the engine's own voices: the banks converted by
    /// tools/convert_fmod.py (GameData/fmod: index.json, one program per bank; the samples as audio/fmod_*.ogg clips).
    /// Instances step in Studio::System::update (the game calls it once a frame), by the audio clock's time since the
    /// last update, and their callbacks fire there (FMODUnity initializes with DEFERRED_CALLBACKS).
    /// Not played yet: snapshots (their bus targets are not in the converted data), VCAs, effects, sustain points.
    /// </summary>
    static class FmodStudio
    {
        public static readonly Dictionary<string, float> Globals = new Dictionary<string, float>();
        public static readonly Dictionary<string, int> Selections = new Dictionary<string, int>();
        public static int Errors, VoicesStarted;
        public static bool TraceJumps = Environment.GetEnvironmentVariable("U360_FMOD_JUMPS") == "1";
        static readonly bool trace = Environment.GetEnvironmentVariable("U360_FMOD_TRACE") == "1";
        /// <summary>Seconds into this update's time the current sub-step is (a voice started now starts that late).</summary>
        public static double Offset;

        static readonly Random random = new Random(0x5eed);
        public static float Random() => (float)random.NextDouble();
        public static float Range(float a, float b) => b > a ? a + (b - a) * Random() : a;

        // ---- handles ----

        static readonly Dictionary<IntPtr, object> handles = new Dictionary<IntPtr, object>();
        static int nextHandle = 0x1000;
        public static IntPtr NewHandle(object o) { var h = (IntPtr)(nextHandle += 4); handles[h] = o; return h; }
        public static T Get<T>(IntPtr h) where T : class => h != IntPtr.Zero && handles.TryGetValue(h, out var o) ? o as T : null;
        public static readonly IntPtr SystemHandle = (IntPtr)0x100, CoreHandle = (IntPtr)0x104;
        public static bool Initialized;

        // ---- banks ----

        static string root;
        static Dictionary<string, object> eventBanks, paths, bankInfo;
        static readonly Dictionary<string, string> idOfPath = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        static readonly Dictionary<string, FBankHandle> banks = new Dictionary<string, FBankHandle>(StringComparer.OrdinalIgnoreCase);
        static readonly List<FTable<FBus>> buses = new List<FTable<FBus>>();   // of the banks parsed so far
        static readonly Dictionary<string, FParam> parameters = new Dictionary<string, FParam>();
        static readonly List<string> parameterIds = new List<string>();
        static readonly HashSet<string> reported = new HashSet<string>();

        public static void Init()
        {
            if (Initialized) return;
            Initialized = true;
            root = AssetDb.Root == null ? null : Path.Combine(AssetDb.Root, "fmod");
            string fn = root == null ? null : Path.Combine(root, "index.json");
            if (fn == null || !File.Exists(fn)) { Log.Line("FMOD: no converted banks (run tools/convert_fmod.py): silent"); return; }
            var index = FJson.Parse(Platform.ReadText(fn));
            eventBanks = FJson.Obj(index, "events") ?? new Dictionary<string, object>();
            paths = FJson.Obj(index, "paths") ?? new Dictionary<string, object>();
            bankInfo = FJson.Obj(index, "bankInfo");
            foreach (var kv in paths) if (kv.Value is string p) idOfPath[p] = kv.Key;
            Log.Line($"FMOD: {eventBanks.Count} events, {paths.Count} paths");
        }

        public static FBankHandle LoadBank(string name)
        {
            if (banks.TryGetValue(name, out var b)) return b;
            b = new FBankHandle { Name = name };
            string fn = root == null ? null : Path.Combine(root, name + ".json");
            if (fn != null && File.Exists(fn))
            {
                b.File = fn;
                // The bank's parameters now, in its program's order (the parameter ids the game is given follow it); the
                // rest of its program when one of its events is first asked for, unless other banks name its buses or
                // its buses have paths (bankInfo's eager: Master). The game loads every bank at boot (FMODUnity's Load
                // All): their programs were 14 MB of the heap, and 16 of the 33 banks are DLC content.
                var info = bankInfo != null && bankInfo.TryGetValue(name, out var bi) ? bi : null;
                var ps = info == null ? null : FJson.Obj(info, "parameters");
                if (ps != null)
                    foreach (var kv in ps)
                        if (!parameters.ContainsKey(kv.Key)) { parameters[kv.Key] = FParam.Read(kv.Key, kv.Value); parameterIds.Add(kv.Key); }
                if (info == null || FJson.Bool(info, "eager")) Parse(b);
            }
            b.Handle = NewHandle(b);
            banks[name] = b;
            return b;
        }

        public static int BanksParsed, BanksDeferred;

        internal static void Parse(FBankHandle b)
        {
            string fn = b.File;
            if (fn == null) return;
            b.File = null;
            long t0 = Environment.TickCount64;
            var data = FBank.Load(fn, b.Name);
            b.data = data;
            if (data.Buses.Count > 0) buses.Add(data.Buses);
            foreach (var kv in data.Params)
                if (parameters.TryAdd(kv.Key, kv.Value)) parameterIds.Add(kv.Key);
            BanksParsed++;
            Log.Line($"FMOD: bank {b.Name}: {data.Events.Count} events, {data.Nodes.Count} nodes ({Environment.TickCount64 - t0} ms)");
        }

        public static void UnloadBank(FBankHandle b)
        {
            banks.Remove(b.Name);
            handles.Remove(b.Handle);
        }

        public static FEvent Event(string id)
        {
            if (id == null || eventBanks == null || !eventBanks.TryGetValue(id, out var bank)) return null;
            string name = bank as string;
            if (!banks.TryGetValue(name, out var b))
            {
                // an event of a bank the game has not loaded: Studio fails it; loaded here (and said once)
                if (reported.Add("bank:" + name)) Log.Line($"FMOD: bank {name} loaded for event {PathOf(id)}");
                b = LoadBank(name);
            }
            return b.Data != null && b.Data.Events.TryGetValue(id, out var e) ? e : null;
        }

        public static FEvent EventById(string id, FBank from) => from.Events.TryGetValue(id, out var e) ? e : Event(id);

        public static string PathOf(string id) => paths != null && id != null && paths.TryGetValue(id, out var p) ? p as string : null;
        public static string IdOf(string path) => path != null && idOfPath.TryGetValue(path, out var id) ? id : null;

        public static FBus FindBus(FBank bank, string id)
        {
            if (id == null) return null;
            if (bank.Buses.TryGetValue(id, out var b)) return b;
            foreach (var t in buses) if (t.TryGetValue(id, out b)) return b;
            return null;
        }

        public static FParam Param(string name) => name != null && parameters.TryGetValue(name, out var p) ? p : null;
        public static int ParamIndex(string name) => parameterIds.IndexOf(name);
        public static string ParamName(uint index) => index >= 1 && index <= parameterIds.Count ? parameterIds[(int)index - 1] : null;

        // ---- buses ----

        static readonly Dictionary<string, FBusState> busStates = new Dictionary<string, FBusState>();

        public static FBusState BusState(string id)
        {
            if (!busStates.TryGetValue(id, out var s))
            {
                s = new FBusState { Id = id, Path = PathOf(id) };
                busStates[id] = s;
            }
            return s;
        }

        public static IntPtr BusHandle(FBusState s) { if (s.Handle == IntPtr.Zero) s.Handle = NewHandle(s); return s.Handle; }

        public static float BusGain(string id) => busStates.TryGetValue(id, out var s) ? (s.Mute ? 0f : s.Volume) : 1f;

        static readonly Dictionary<FEvent, FBusState[]> chains = new Dictionary<FEvent, FBusState[]>();

        /// <summary>The mixer buses an event plays into, from its own to the master.</summary>
        static FBusState[] Chain(FEvent ev)
        {
            if (chains.TryGetValue(ev, out var c)) return c;
            var list = new List<FBusState>();
            string id = ev.Bus;
            for (int depth = 0; depth < 32 && id != null; depth++)
            {
                var b = FindBus(ev.Bank, id);
                if (b == null) break;
                list.Add(BusState(id));
                id = b.Parent;
            }
            c = list.ToArray();
            chains[ev] = c;
            return c;
        }

        static bool InBus(FEvent ev, FBusState bus) => Array.IndexOf(Chain(ev), bus) >= 0;

        static bool BusPaused(FEvent ev)
        {
            foreach (var b in Chain(ev)) if (b.Paused) return true;
            return false;
        }

        public static void StopBus(FBusState bus, bool immediate)
        {
            foreach (var i in instances.ToArray()) if (InBus(i.Def, bus)) Stop(i, immediate);
        }

        // ---- descriptions ----

        static readonly Dictionary<FEvent, FDesc> descs = new Dictionary<FEvent, FDesc>();

        public static FDesc Desc(FEvent ev)
        {
            if (!descs.TryGetValue(ev, out var d)) { d = new FDesc { Ev = ev }; d.Handle = NewHandle(d); descs[ev] = d; }
            return d;
        }

        // ---- instances ----

        static readonly List<FInstance> instances = new List<FInstance>();
        static readonly Dictionary<FEvent, double> lastStart = new Dictionary<FEvent, double>();

        public static FInstance Create(FEvent ev)
        {
            var i = new FInstance { Def = ev };
            i.Handle = NewHandle(i);
            instances.Add(i);
            return i;
        }

        public static int InstanceCount(FEvent ev) { int n = 0; foreach (var i in instances) if (i.Def == ev) n++; return n; }
        public static IEnumerable<FInstance> InstancesOf(FEvent ev) { foreach (var i in instances) if (i.Def == ev) yield return i; }

        static double now;

        public static void Start(FInstance i)
        {
            var ev = i.Def;
            if (ev.Cooldown > 0 && lastStart.TryGetValue(ev, out double t0) && now - t0 < ev.Cooldown)
            {
                Queue(i, FS.EVENT_CALLBACK_TYPE.START_FAILED);
                return;
            }
            bool restart = i.Root != null || (i.State != FS.PLAYBACK_STATE.STOPPED && !ev.Snapshot);
            if (i.Root != null) { i.Root.Destroy(); i.Root = null; }
            if (ev.Polyphony > 0 && !restart)
            {
                // the event's instance limit: the oldest playing one gives way (Studio's default stealing)
                FInstance oldest = null; int playing = 0;
                foreach (var o in instances)
                    if (o != i && o.Def == ev && o.Root != null)
                    {
                        playing++;
                        if (oldest == null || o.StartedAt < oldest.StartedAt) oldest = o;
                    }
                if (playing >= ev.Polyphony && oldest != null) Stop(oldest, true);
            }
            lastStart[ev] = now;
            i.StartedAt = now;
            i.State = FS.PLAYBACK_STATE.STARTING;
            i.VoicesPaused = false;
            if (!ev.Snapshot)
            {
                i.Root = new FPlayer(i, ev.Bank, ev, null, null, ev.Id);
                foreach (var kv in i.Params) i.Root.SetParameter(kv.Key, kv.Value, true);
                if (i.PendingSeek >= 0) { i.Root.Seek(i.PendingSeek); i.PendingSeek = -1; }
            }
            Queue(i, restart ? FS.EVENT_CALLBACK_TYPE.RESTARTED : FS.EVENT_CALLBACK_TYPE.STARTING);
            if (trace) Log.Line($"FMOD start {ev.Path ?? ev.Id}");
        }

        public static void Stop(FInstance i, bool immediate)
        {
            if (i.State == FS.PLAYBACK_STATE.STOPPED) return;
            if (immediate || i.Root == null)
            {
                i.Root?.Destroy();
                i.Root = null;
                i.State = FS.PLAYBACK_STATE.STOPPED;
                Queue(i, FS.EVENT_CALLBACK_TYPE.STOPPED);
            }
            else
            {
                i.Root.StopAllowFadeout();
                i.State = FS.PLAYBACK_STATE.STOPPING;
            }
        }

        public static void Release(FInstance i) => i.Released = true;

        public static void SetParameter(FInstance i, string name, float value, bool ignoreSeek)
        {
            var p = Param(name);
            if (p != null) value = Math.Clamp(value, Math.Min(p.Min, p.Max), Math.Max(p.Min, p.Max));
            i.Params[name] = value;
            i.Root?.SetParameter(name, value, ignoreSeek);
        }

        public static float GetParameter(FInstance i, string name)
        {
            if (i.Root != null) return i.Root.Parameter(name);
            if (i.Params.TryGetValue(name, out var v)) return v;
            return Param(name)?.Default ?? 0f;
        }

        // ---- listener ----

        static FM.ATTRIBUTES_3D listener;
        static FM.VECTOR attenuation;
        static bool hasListener, hasAttenuation;

        public static void SetListener(in FM.ATTRIBUTES_3D a, FM.VECTOR? atten)
        {
            listener = a; hasListener = true;
            hasAttenuation = atten.HasValue;
            if (atten.HasValue) attenuation = atten.Value;
        }

        public static void GetListener(out FM.ATTRIBUTES_3D a, out FM.VECTOR atten)
        {
            a = listener;
            atten = hasAttenuation ? attenuation : listener.position;
        }

        static float Dot(FM.VECTOR a, FM.VECTOR b) => a.x * b.x + a.y * b.y + a.z * b.z;
        static FM.VECTOR Sub(FM.VECTOR a, FM.VECTOR b) => new FM.VECTOR { x = a.x - b.x, y = a.y - b.y, z = a.z - b.z };

        /// <summary>The event's spatializer: its distance attenuation (the rolloff between its min and max distance)
        /// and its pan from where it is to the listener's right, scaled by the pan blend.</summary>
        static void Spatialize(FInstance i)
        {
            var ev = i.Def;
            if (!i.Has3D || !hasListener) { i.Gain3D = 1f; i.Pan = 0f; i.Distance = 0f; return; }
            var heard = hasAttenuation ? attenuation : listener.position;
            var d3 = Sub(i.Attr.position, heard);
            float d = MathF.Sqrt(Dot(d3, d3));
            i.Distance = d;
            var sp = ev.Spatial;
            if (sp == null) { i.Gain3D = 1f; i.Pan = 0f; return; }
            float min = sp.Override ? sp.Min : ev.Min, max = sp.Override ? sp.Max : ev.Max;
            if (i.MinDistance >= 0) min = i.MinDistance;
            if (i.MaxDistance >= 0) max = i.MaxDistance;
            float g;
            if (d <= min) g = 1f;
            else if (d >= max && sp.Rolloff != 2) g = 0f;
            else
            {
                float t = max > min ? (d - min) / (max - min) : 1f;
                switch (sp.Rolloff)
                {
                    case 1: g = 1f - t; break;                                       // linear
                    case 2: g = min / Math.Min(d, Math.Max(max, min)); break;          // inverse (constant past max)
                    case 3: g = Math.Min(min / d, (1f - t) * (1f - t)); break;         // inverse tapered
                    default: g = (1f - t) * (1f - t); break;                          // linear squared
                }
            }
            i.Gain3D = Math.Clamp(g, 0f, 1f);
            // pan: the direction from the listener (not the attenuation object) along its right
            var up = listener.up; var fwd = listener.forward;
            var right = new FM.VECTOR { x = up.y * fwd.z - up.z * fwd.y, y = up.z * fwd.x - up.x * fwd.z, z = up.x * fwd.y - up.y * fwd.x };
            float rl = MathF.Sqrt(Dot(right, right));
            var dir = Sub(i.Attr.position, listener.position);
            float dl = MathF.Sqrt(Dot(dir, dir));
            i.Pan = rl > 1e-5f && dl > 1e-4f ? Math.Clamp(Dot(dir, right) / (rl * dl), -1f, 1f) * sp.Pan : 0f;
        }

        // ---- update ----

        static double lastDsp = -1;
        static readonly List<(FInstance I, FS.EVENT_CALLBACK_TYPE Type, IntPtr Param)> pending = new List<(FInstance, FS.EVENT_CALLBACK_TYPE, IntPtr)>();
        const double EPS = 0.0000001;

        static void Queue(FInstance i, FS.EVENT_CALLBACK_TYPE type, IntPtr param = default) => pending.Add((i, type, param));

        public static void Marker(FInstance i, string name, double at)
        {
            var mask = i.Callback != null ? i.Mask : descs.TryGetValue(i.Def, out var d) && d.Callback != null ? d.Mask : 0;
            if ((mask & FS.EVENT_CALLBACK_TYPE.TIMELINE_MARKER) == 0) return;
            // TIMELINE_MARKER_PROPERTIES: the marker's name (UTF-8) and position (ms); freed after the callback
            var bytes = Encoding.UTF8.GetBytes(name + "\0");
            IntPtr block = Marshal.AllocHGlobal(IntPtr.Size + 8 + bytes.Length);
            IntPtr text = block + IntPtr.Size + 8;
            Marshal.Copy(bytes, 0, text, bytes.Length);
            Marshal.WriteIntPtr(block, text);
            Marshal.WriteInt32(block + IntPtr.Size, (int)Math.Round(at * 1000));
            Queue(i, FS.EVENT_CALLBACK_TYPE.TIMELINE_MARKER, block);
        }

        /// <summary>Studio::System::update: every instance steps by the audio clock's time since the last update.</summary>
        public static void Update()
        {
            double dsp = Audio.DspTime;
            double dt = lastDsp < 0 ? 0 : Math.Max(0, dsp - lastDsp);
            lastDsp = dsp;
            now += dt;
            for (int n = 0; n < instances.Count; n++)
            {
                var i = instances[n];
                if (i.State == FS.PLAYBACK_STATE.STARTING)
                {
                    i.State = i.Root != null || i.Def.Snapshot ? FS.PLAYBACK_STATE.PLAYING : FS.PLAYBACK_STATE.STOPPED;
                    Queue(i, FS.EVENT_CALLBACK_TYPE.STARTED);
                }
                var r = i.Root;
                if (r != null)
                {
                    bool paused = i.Paused || BusPaused(i.Def);
                    if (paused != i.VoicesPaused) { r.PauseVoices(paused); i.VoicesPaused = paused; }
                    if (!paused)
                    {
                        Spatialize(i);
                        Offset = 0;
                        r.Tick();
                        double t = 0;
                        for (int guard = 0; t < dt - EPS && !r.Done && guard < 512; guard++)
                        {
                            double step = Math.Min(dt - t, Math.Max(r.Boundary(), 0.0001));
                            r.Advance(step);
                            t += step;
                            Offset = t;
                            r.Tick();
                        }
                        Offset = 0;
                        if (!r.Done) r.ApplyLevels();
                    }
                    if (r.Done)
                    {
                        r.Destroy();
                        i.Root = null;
                        i.State = FS.PLAYBACK_STATE.STOPPED;
                        Queue(i, FS.EVENT_CALLBACK_TYPE.STOPPED);
                        if (trace) Log.Line($"FMOD stopped {i.Def.Path ?? i.Def.Id}");
                    }
                }
                else if (i.State == FS.PLAYBACK_STATE.STOPPING)
                {
                    i.State = FS.PLAYBACK_STATE.STOPPED;
                    Queue(i, FS.EVENT_CALLBACK_TYPE.STOPPED);
                }
            }
            FVoice.UpdateAll(dt);
            // released instances go once stopped (their callbacks still reach the game first)
            for (int n = instances.Count - 1; n >= 0; n--)
            {
                var i = instances[n];
                if (i.Released && i.State == FS.PLAYBACK_STATE.STOPPED && i.Root == null)
                {
                    instances.RemoveAt(n);
                    Queue(i, FS.EVENT_CALLBACK_TYPE.DESTROYED);
                }
            }
            Fire();
        }

        static readonly List<(FInstance I, FS.EVENT_CALLBACK_TYPE Type, IntPtr Param)> firing = new List<(FInstance, FS.EVENT_CALLBACK_TYPE, IntPtr)>();

        static void Fire()
        {
            if (pending.Count == 0) return;
            firing.Clear();
            firing.AddRange(pending);
            pending.Clear();
            foreach (var (i, type, param) in firing)
            {
                var cb = i.Callback; var mask = i.Mask;
                if (cb == null && descs.TryGetValue(i.Def, out var d)) { cb = d.Callback; mask = d.Mask; }
                try
                {
                    if (cb != null && (mask & type) != 0) cb(type, i.Handle, param);
                }
                catch (Exception e) { Log.Line($"FMOD callback {type} on {i.Def.Path}: {e.GetType().Name}: {e.Message}"); }
                if (param != IntPtr.Zero) Marshal.FreeHGlobal(param);
                if (type == FS.EVENT_CALLBACK_TYPE.DESTROYED) handles.Remove(i.Handle);
            }
            firing.Clear();
        }

        public static int Count => instances.Count;
        public static IEnumerable<FBankHandle> Banks => banks.Values;

        // ---- strings ----

        public static string Utf8(byte[] b)
        {
            if (b == null) return null;
            int n = Array.IndexOf(b, (byte)0);
            return Encoding.UTF8.GetString(b, 0, n < 0 ? b.Length : n);
        }

        public static FM.RESULT WriteString(string s, IntPtr dst, int size, out int retrieved)
        {
            var bytes = Encoding.UTF8.GetBytes(s ?? "");
            retrieved = bytes.Length + 1;
            if (dst == IntPtr.Zero || size <= 0) return FM.RESULT.ERR_TRUNCATED;
            int n = Math.Min(bytes.Length, size - 1);
            Marshal.Copy(bytes, 0, dst, n);
            Marshal.WriteByte(dst + n, 0);
            return n < bytes.Length ? FM.RESULT.ERR_TRUNCATED : FM.RESULT.OK;
        }

        public static string GuidString(in FM.GUID g)
        {
            Span<byte> b = stackalloc byte[16];
            BinaryPrimitives.WriteInt32LittleEndian(b, g.Data1);
            BinaryPrimitives.WriteInt32LittleEndian(b.Slice(4), g.Data2);
            BinaryPrimitives.WriteInt32LittleEndian(b.Slice(8), g.Data3);
            BinaryPrimitives.WriteInt32LittleEndian(b.Slice(12), g.Data4);
            return new Guid(b).ToString();
        }

        public static FM.GUID ToGuid(string s)
        {
            var b = Guid.Parse(s).ToByteArray();
            return new FM.GUID
            {
                Data1 = BinaryPrimitives.ReadInt32LittleEndian(b), Data2 = BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(4)),
                Data3 = BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(8)), Data4 = BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(12)),
            };
        }

        static readonly Dictionary<string, IntPtr> nativeNames = new Dictionary<string, IntPtr>();

        /// <summary>A parameter's description (its name a UTF-8 copy kept for good, as Studio's own strings are).</summary>
        public static FS.PARAMETER_DESCRIPTION Describe(FParam p)
        {
            if (!nativeNames.TryGetValue(p.Name, out var name))
            {
                var bytes = Encoding.UTF8.GetBytes(p.Name + "\0");
                name = Marshal.AllocHGlobal(bytes.Length);
                Marshal.Copy(bytes, 0, name, bytes.Length);
                nativeNames[p.Name] = name;
            }
            int index = ParamIndex(p.Name);
            uint flags = 0;
            if (p.Discrete) flags |= 0x8 | 0x10;
            if (p.Auto != null) flags |= 0x2;
            return new FS.PARAMETER_DESCRIPTION
            {
                name = new FM.StringWrapper(name),
                id = new FS.PARAMETER_ID { data1 = (uint)(index + 1), data2 = 0x464d4f44 },
                minimum = p.Min, maximum = p.Max, defaultvalue = p.Default,
                type = (FS.PARAMETER_TYPE)0, flags = (FS.PARAMETER_FLAGS)flags,
            };
        }
    }
}

namespace Unity360.Engine
{
    /// <summary>The FMOD Studio API's P/Invokes (FMODUnity's wrapper, fmodstudio), on Fmod/FmodStudio.</summary>
    public static partial class Icalls
    {
        static FM.RESULT Ok => FM.RESULT.OK;
        static FM.RESULT Invalid => FM.RESULT.ERR_INVALID_HANDLE;
        static FM.RESULT NotFound => FM.RESULT.ERR_EVENT_NOTFOUND;

        // ---- Util ----

        public static FM.RESULT FMOD_Studio_Util__FMOD_Studio_ParseID(byte[] idString, out FM.GUID id)
        {
            string s = FmodStudio.Utf8(idString);
            if (s != null && Guid.TryParse(s, out var g)) { id = FmodStudio.ToGuid(g.ToString()); return Ok; }
            id = default;
            return FM.RESULT.ERR_INVALID_PARAM;
        }

        // ---- System ----

        public static FM.RESULT FMOD_Studio_System__FMOD_Studio_System_Create(out IntPtr system, uint headerversion) { system = FmodStudio.SystemHandle; return Ok; }
        public static bool FMOD_Studio_System__FMOD_Studio_System_IsValid(IntPtr system) => system == FmodStudio.SystemHandle;
        public static FM.RESULT FMOD_Studio_System__FMOD_Studio_System_SetAdvancedSettings(IntPtr system, ref FS.ADVANCEDSETTINGS settings) => Ok;
        public static FM.RESULT FMOD_Studio_System__FMOD_Studio_System_GetAdvancedSettings(IntPtr system, out FS.ADVANCEDSETTINGS settings) { settings = default; return Ok; }
        public static FM.RESULT FMOD_Studio_System__FMOD_Studio_System_Initialize(IntPtr system, int maxchannels, FS.INITFLAGS studioflags, FM.INITFLAGS flags, IntPtr extradriverdata)
        {
            FmodStudio.Init();
            return Ok;
        }
        public static FM.RESULT FMOD_Studio_System__FMOD_Studio_System_Release(IntPtr system) => Ok;
        public static FM.RESULT FMOD_Studio_System__FMOD_Studio_System_Update(IntPtr system) { if (FmodStudio.Initialized) FmodStudio.Update(); return Ok; }
        public static FM.RESULT FMOD_Studio_System__FMOD_Studio_System_GetCoreSystem(IntPtr system, out IntPtr coresystem) { coresystem = FmodStudio.CoreHandle; return Ok; }

        public static FM.RESULT FMOD_Studio_System__FMOD_Studio_System_GetEvent(IntPtr system, byte[] path, out IntPtr _event)
        {
            _event = IntPtr.Zero;
            string p = FmodStudio.Utf8(path);
            string id = p != null && p.StartsWith("{") ? p.Trim('{', '}') : FmodStudio.IdOf(p);
            var ev = FmodStudio.Event(id);
            if (ev == null) return NotFound;
            _event = FmodStudio.Desc(ev).Handle;
            return Ok;
        }

        public static FM.RESULT FMOD_Studio_System__FMOD_Studio_System_GetEventByID(IntPtr system, ref FM.GUID id, out IntPtr _event)
        {
            _event = IntPtr.Zero;
            var ev = FmodStudio.Event(FmodStudio.GuidString(id));
            if (ev == null) return NotFound;
            _event = FmodStudio.Desc(ev).Handle;
            return Ok;
        }

        static FM.RESULT Bus(string id, out IntPtr bus)
        {
            bus = IntPtr.Zero;
            if (id == null) return NotFound;
            bus = FmodStudio.BusHandle(FmodStudio.BusState(id));
            return Ok;
        }

        public static FM.RESULT FMOD_Studio_System__FMOD_Studio_System_GetBus(IntPtr system, byte[] path, out IntPtr bus)
        {
            string p = FmodStudio.Utf8(path);
            string id = FmodStudio.IdOf(p);
            if (id == null || !p.StartsWith("bus:")) { bus = IntPtr.Zero; return NotFound; }
            return Bus(id, out bus);
        }

        public static FM.RESULT FMOD_Studio_System__FMOD_Studio_System_GetBusByID(IntPtr system, ref FM.GUID id, out IntPtr bus) => Bus(FmodStudio.GuidString(id), out bus);

        static readonly Dictionary<string, FVca> vcas = new Dictionary<string, FVca>();

        static FM.RESULT Vca(string id, out IntPtr vca)
        {
            vca = IntPtr.Zero;
            if (id == null) return NotFound;
            if (!vcas.TryGetValue(id, out var v)) { v = new FVca { Id = id, Path = FmodStudio.PathOf(id) }; v.Handle = FmodStudio.NewHandle(v); vcas[id] = v; }
            vca = v.Handle;
            return Ok;
        }

        public static FM.RESULT FMOD_Studio_System__FMOD_Studio_System_GetVCA(IntPtr system, byte[] path, out IntPtr vca) => Vca(FmodStudio.IdOf(FmodStudio.Utf8(path)), out vca);
        public static FM.RESULT FMOD_Studio_System__FMOD_Studio_System_GetVCAByID(IntPtr system, ref FM.GUID id, out IntPtr vca) => Vca(FmodStudio.GuidString(id), out vca);

        public static FM.RESULT FMOD_Studio_System__FMOD_Studio_System_GetBank(IntPtr system, byte[] path, out IntPtr bank)
        {
            bank = IntPtr.Zero;
            string p = FmodStudio.Utf8(path);
            if (p == null) return NotFound;
            string name = p.StartsWith("bank:/") ? p.Substring(6) : Path.GetFileNameWithoutExtension(p);
            foreach (var b in FmodStudio.Banks) if (string.Equals(b.Name, name, StringComparison.OrdinalIgnoreCase)) { bank = b.Handle; return Ok; }
            return NotFound;
        }

        public static FM.RESULT FMOD_Studio_System__FMOD_Studio_System_GetBankByID(IntPtr system, ref FM.GUID id, out IntPtr bank)
        {
            bank = IntPtr.Zero;
            string p = FmodStudio.PathOf(FmodStudio.GuidString(id));
            if (p == null || !p.StartsWith("bank:/")) return NotFound;
            foreach (var b in FmodStudio.Banks) if (string.Equals(b.Name, p.Substring(6), StringComparison.OrdinalIgnoreCase)) { bank = b.Handle; return Ok; }
            return NotFound;
        }

        public static FM.RESULT FMOD_Studio_System__FMOD_Studio_System_GetParameterDescriptionByName(IntPtr system, byte[] name, out FS.PARAMETER_DESCRIPTION parameter)
        {
            var p = FmodStudio.Param(FmodStudio.Utf8(name));
            parameter = p != null ? FmodStudio.Describe(p) : default;
            return p != null ? Ok : NotFound;
        }

        public static FM.RESULT FMOD_Studio_System__FMOD_Studio_System_GetParameterDescriptionByID(IntPtr system, FS.PARAMETER_ID id, out FS.PARAMETER_DESCRIPTION parameter)
        {
            var p = FmodStudio.Param(FmodStudio.ParamName(id.data1));
            parameter = p != null ? FmodStudio.Describe(p) : default;
            return p != null ? Ok : NotFound;
        }

        static float GlobalValue(string name) => name != null && FmodStudio.Globals.TryGetValue(name, out var v) ? v : FmodStudio.Param(name)?.Default ?? 0f;

        static FM.RESULT SetGlobal(string name, float value)
        {
            if (name == null) return NotFound;
            var p = FmodStudio.Param(name);
            if (p != null) value = Math.Clamp(value, Math.Min(p.Min, p.Max), Math.Max(p.Min, p.Max));
            FmodStudio.Globals[name] = value;
            return Ok;
        }

        static float LabelValue(string name, string label)
        {
            var p = FmodStudio.Param(name);
            int at = p == null || label == null ? -1 : Array.IndexOf(p.Labels, label);
            return at < 0 ? float.NaN : p.Min + at;
        }

        public static FM.RESULT FMOD_Studio_System__FMOD_Studio_System_GetParameterByID(IntPtr system, FS.PARAMETER_ID id, out float value, out float finalvalue)
        { value = finalvalue = GlobalValue(FmodStudio.ParamName(id.data1)); return Ok; }
        public static FM.RESULT FMOD_Studio_System__FMOD_Studio_System_SetParameterByID(IntPtr system, FS.PARAMETER_ID id, float value, bool ignoreseekspeed) => SetGlobal(FmodStudio.ParamName(id.data1), value);
        public static FM.RESULT FMOD_Studio_System__FMOD_Studio_System_SetParameterByIDWithLabel(IntPtr system, FS.PARAMETER_ID id, byte[] label, bool ignoreseekspeed)
        {
            string name = FmodStudio.ParamName(id.data1);
            float v = LabelValue(name, FmodStudio.Utf8(label));
            return float.IsNaN(v) ? NotFound : SetGlobal(name, v);
        }
        public static FM.RESULT FMOD_Studio_System__FMOD_Studio_System_SetParametersByIDs(IntPtr system, FS.PARAMETER_ID[] ids, float[] values, int count, bool ignoreseekspeed)
        {
            for (int k = 0; k < count && k < ids.Length && k < values.Length; k++) SetGlobal(FmodStudio.ParamName(ids[k].data1), values[k]);
            return Ok;
        }
        public static FM.RESULT FMOD_Studio_System__FMOD_Studio_System_GetParameterByName(IntPtr system, byte[] name, out float value, out float finalvalue)
        { value = finalvalue = GlobalValue(FmodStudio.Utf8(name)); return Ok; }
        public static FM.RESULT FMOD_Studio_System__FMOD_Studio_System_SetParameterByName(IntPtr system, byte[] name, float value, bool ignoreseekspeed) => SetGlobal(FmodStudio.Utf8(name), value);
        public static FM.RESULT FMOD_Studio_System__FMOD_Studio_System_SetParameterByNameWithLabel(IntPtr system, byte[] name, byte[] label, bool ignoreseekspeed)
        {
            string n = FmodStudio.Utf8(name);
            float v = LabelValue(n, FmodStudio.Utf8(label));
            return float.IsNaN(v) ? NotFound : SetGlobal(n, v);
        }

        public static FM.RESULT FMOD_Studio_System__FMOD_Studio_System_LookupID(IntPtr system, byte[] path, out FM.GUID id)
        {
            string g = FmodStudio.IdOf(FmodStudio.Utf8(path));
            id = g != null ? FmodStudio.ToGuid(g) : default;
            return g != null ? Ok : NotFound;
        }

        public static FM.RESULT FMOD_Studio_System__FMOD_Studio_System_LookupPath(IntPtr system, ref FM.GUID id, IntPtr path, int size, out int retrieved)
        {
            string p = FmodStudio.PathOf(FmodStudio.GuidString(id));
            if (p == null) { retrieved = 0; return NotFound; }
            return FmodStudio.WriteString(p, path, size, out retrieved);
        }

        public static FM.RESULT FMOD_Studio_System__FMOD_Studio_System_GetNumListeners(IntPtr system, out int numlisteners) { numlisteners = 1; return Ok; }
        public static FM.RESULT FMOD_Studio_System__FMOD_Studio_System_SetNumListeners(IntPtr system, int numlisteners) => Ok;

        public static FM.RESULT FMOD_Studio_System__FMOD_Studio_System_GetListenerAttributes_0(IntPtr system, int listener, out FM.ATTRIBUTES_3D attributes, IntPtr zero)
        { FmodStudio.GetListener(out attributes, out _); return Ok; }
        public static FM.RESULT FMOD_Studio_System__FMOD_Studio_System_GetListenerAttributes_1(IntPtr system, int listener, out FM.ATTRIBUTES_3D attributes, out FM.VECTOR attenuationposition)
        { FmodStudio.GetListener(out attributes, out attenuationposition); return Ok; }
        public static FM.RESULT FMOD_Studio_System__FMOD_Studio_System_SetListenerAttributes_0(IntPtr system, int listener, ref FM.ATTRIBUTES_3D attributes, IntPtr zero)
        { if (listener == 0) FmodStudio.SetListener(attributes, null); return Ok; }
        public static FM.RESULT FMOD_Studio_System__FMOD_Studio_System_SetListenerAttributes_1(IntPtr system, int listener, ref FM.ATTRIBUTES_3D attributes, ref FM.VECTOR attenuationposition)
        { if (listener == 0) FmodStudio.SetListener(attributes, attenuationposition); return Ok; }

        public static FM.RESULT FMOD_Studio_System__FMOD_Studio_System_LoadBankFile(IntPtr system, byte[] filename, FS.LOAD_BANK_FLAGS flags, out IntPtr bank)
        {
            FmodStudio.Init();
            string fn = FmodStudio.Utf8(filename) ?? "";
            string name = Path.GetFileName(fn.Replace('\\', '/'));
            if (name.EndsWith(".bank", StringComparison.OrdinalIgnoreCase)) name = name.Substring(0, name.Length - 5);
            bank = FmodStudio.LoadBank(name).Handle;
            return Ok;
        }

        public static FM.RESULT FMOD_Studio_System__FMOD_Studio_System_LoadBankCustom(IntPtr system, ref FS.BANK_INFO info, FS.LOAD_BANK_FLAGS flags, out IntPtr bank)
        { bank = IntPtr.Zero; return FM.RESULT.ERR_UNSUPPORTED; }

        public static FM.RESULT FMOD_Studio_System__FMOD_Studio_System_UnloadAll(IntPtr system)
        {
            foreach (var b in new List<FBankHandle>(FmodStudio.Banks)) FmodStudio.UnloadBank(b);
            return Ok;
        }

        public static FM.RESULT FMOD_Studio_System__FMOD_Studio_System_FlushCommands(IntPtr system) => Ok;
        public static FM.RESULT FMOD_Studio_System__FMOD_Studio_System_FlushSampleLoading(IntPtr system) => Ok;

        public static FM.RESULT FMOD_Studio_System__FMOD_Studio_System_GetBankCount(IntPtr system, out int count) { count = new List<FBankHandle>(FmodStudio.Banks).Count; return Ok; }
        public static FM.RESULT FMOD_Studio_System__FMOD_Studio_System_GetBankList(IntPtr system, IntPtr[] array, int capacity, out int count)
        {
            count = 0;
            foreach (var b in FmodStudio.Banks) { if (array == null || count >= capacity || count >= array.Length) break; array[count++] = b.Handle; }
            return Ok;
        }

        static IntPtr systemUserData;
        public static FM.RESULT FMOD_Studio_System__FMOD_Studio_System_SetCallback(IntPtr system, FS.SYSTEM_CALLBACK callback, FS.SYSTEM_CALLBACK_TYPE callbackmask) => Ok;
        public static FM.RESULT FMOD_Studio_System__FMOD_Studio_System_GetUserData(IntPtr system, out IntPtr userdata) { userdata = systemUserData; return Ok; }
        public static FM.RESULT FMOD_Studio_System__FMOD_Studio_System_SetUserData(IntPtr system, IntPtr userdata) { systemUserData = userdata; return Ok; }

        // ---- EventDescription ----

        static FDesc D(IntPtr h) => FmodStudio.Get<FDesc>(h);

        public static bool FMOD_Studio_EventDescription__FMOD_Studio_EventDescription_IsValid(IntPtr eventdescription) => D(eventdescription) != null;

        public static FM.RESULT FMOD_Studio_EventDescription__FMOD_Studio_EventDescription_GetID(IntPtr eventdescription, out FM.GUID id)
        {
            var d = D(eventdescription);
            id = d != null ? FmodStudio.ToGuid(d.Ev.Id) : default;
            return d != null ? Ok : Invalid;
        }

        public static FM.RESULT FMOD_Studio_EventDescription__FMOD_Studio_EventDescription_GetPath(IntPtr eventdescription, IntPtr path, int size, out int retrieved)
        {
            var d = D(eventdescription);
            if (d == null) { retrieved = 0; return Invalid; }
            return FmodStudio.WriteString(d.Ev.Path ?? "", path, size, out retrieved);
        }

        public static FM.RESULT FMOD_Studio_EventDescription__FMOD_Studio_EventDescription_GetParameterDescriptionCount(IntPtr eventdescription, out int count)
        {
            var d = D(eventdescription);
            count = d?.Ev.Parameters.Length ?? 0;
            return d != null ? Ok : Invalid;
        }

        public static FM.RESULT FMOD_Studio_EventDescription__FMOD_Studio_EventDescription_GetParameterDescriptionByIndex(IntPtr eventdescription, int index, out FS.PARAMETER_DESCRIPTION parameter)
        {
            var d = D(eventdescription);
            parameter = default;
            if (d == null) return Invalid;
            if (index < 0 || index >= d.Ev.Parameters.Length) return FM.RESULT.ERR_INVALID_PARAM;
            var p = FmodStudio.Param(d.Ev.Parameters[index]);
            if (p == null) return NotFound;
            parameter = FmodStudio.Describe(p);
            return Ok;
        }

        public static FM.RESULT FMOD_Studio_EventDescription__FMOD_Studio_EventDescription_GetParameterDescriptionByName(IntPtr eventdescription, byte[] name, out FS.PARAMETER_DESCRIPTION parameter)
        {
            var d = D(eventdescription);
            parameter = default;
            if (d == null) return Invalid;
            var p = FmodStudio.Param(FmodStudio.Utf8(name));
            if (p == null) return NotFound;
            parameter = FmodStudio.Describe(p);
            return Ok;
        }

        public static FM.RESULT FMOD_Studio_EventDescription__FMOD_Studio_EventDescription_GetParameterDescriptionByID(IntPtr eventdescription, FS.PARAMETER_ID id, out FS.PARAMETER_DESCRIPTION parameter)
        {
            var p = FmodStudio.Param(FmodStudio.ParamName(id.data1));
            parameter = p != null ? FmodStudio.Describe(p) : default;
            return p != null ? Ok : NotFound;
        }

        static FM.RESULT Label(FParam p, int labelindex, IntPtr label, int size, out int retrieved)
        {
            retrieved = 0;
            if (p == null) return NotFound;
            if (labelindex < 0 || labelindex >= p.Labels.Length) return FM.RESULT.ERR_INVALID_PARAM;
            return FmodStudio.WriteString(p.Labels[labelindex], label, size, out retrieved);
        }

        public static FM.RESULT FMOD_Studio_EventDescription__FMOD_Studio_EventDescription_GetParameterLabelByIndex(IntPtr eventdescription, int index, int labelindex, IntPtr label, int size, out int retrieved)
        {
            var d = D(eventdescription);
            var p = d != null && index >= 0 && index < d.Ev.Parameters.Length ? FmodStudio.Param(d.Ev.Parameters[index]) : null;
            return Label(p, labelindex, label, size, out retrieved);
        }
        public static FM.RESULT FMOD_Studio_EventDescription__FMOD_Studio_EventDescription_GetParameterLabelByName(IntPtr eventdescription, byte[] name, int labelindex, IntPtr label, int size, out int retrieved)
            => Label(FmodStudio.Param(FmodStudio.Utf8(name)), labelindex, label, size, out retrieved);
        public static FM.RESULT FMOD_Studio_EventDescription__FMOD_Studio_EventDescription_GetParameterLabelByID(IntPtr eventdescription, FS.PARAMETER_ID id, int labelindex, IntPtr label, int size, out int retrieved)
            => Label(FmodStudio.Param(FmodStudio.ParamName(id.data1)), labelindex, label, size, out retrieved);
        public static FM.RESULT FMOD_Studio_System__FMOD_Studio_System_GetParameterLabelByName(IntPtr system, byte[] name, int labelindex, IntPtr label, int size, out int retrieved)
            => Label(FmodStudio.Param(FmodStudio.Utf8(name)), labelindex, label, size, out retrieved);
        public static FM.RESULT FMOD_Studio_System__FMOD_Studio_System_GetParameterLabelByID(IntPtr system, FS.PARAMETER_ID id, int labelindex, IntPtr label, int size, out int retrieved)
            => Label(FmodStudio.Param(FmodStudio.ParamName(id.data1)), labelindex, label, size, out retrieved);

        public static FM.RESULT FMOD_Studio_EventDescription__FMOD_Studio_EventDescription_GetLength(IntPtr eventdescription, out int length)
        {
            var d = D(eventdescription);
            length = d?.Ev.LengthMs ?? 0;
            return d != null ? Ok : Invalid;
        }

        public static FM.RESULT FMOD_Studio_EventDescription__FMOD_Studio_EventDescription_IsSnapshot(IntPtr eventdescription, out bool snapshot)
        { var d = D(eventdescription); snapshot = d?.Ev.Snapshot ?? false; return d != null ? Ok : Invalid; }

        /// <summary>One-shot: an event that ends by itself (a timeline end, no loop region to return to).</summary>
        public static FM.RESULT FMOD_Studio_EventDescription__FMOD_Studio_EventDescription_IsOneshot(IntPtr eventdescription, out bool oneshot)
        {
            var d = D(eventdescription);
            oneshot = d != null && !d.Ev.Snapshot && d.Ev.End > 0 && d.Ev.Transitions.Length == 0;
            return d != null ? Ok : Invalid;
        }

        public static FM.RESULT FMOD_Studio_EventDescription__FMOD_Studio_EventDescription_IsStream(IntPtr eventdescription, out bool isStream) { isStream = false; return D(eventdescription) != null ? Ok : Invalid; }
        public static FM.RESULT FMOD_Studio_EventDescription__FMOD_Studio_EventDescription_Is3D(IntPtr eventdescription, out bool is3D)
        { var d = D(eventdescription); is3D = d?.Ev.Spatial != null; return d != null ? Ok : Invalid; }
        public static FM.RESULT FMOD_Studio_EventDescription__FMOD_Studio_EventDescription_IsDopplerEnabled(IntPtr eventdescription, out bool doppler) { doppler = false; return Ok; }
        public static FM.RESULT FMOD_Studio_EventDescription__FMOD_Studio_EventDescription_HasSustainPoint(IntPtr eventdescription, out bool sustainPoint) { sustainPoint = false; return Ok; }

        public static FM.RESULT FMOD_Studio_EventDescription__FMOD_Studio_EventDescription_CreateInstance(IntPtr eventdescription, out IntPtr instance)
        {
            var d = D(eventdescription);
            instance = d != null ? FmodStudio.Create(d.Ev).Handle : IntPtr.Zero;
            return d != null ? Ok : Invalid;
        }

        public static FM.RESULT FMOD_Studio_EventDescription__FMOD_Studio_EventDescription_GetInstanceCount(IntPtr eventdescription, out int count)
        { var d = D(eventdescription); count = d != null ? FmodStudio.InstanceCount(d.Ev) : 0; return d != null ? Ok : Invalid; }

        public static FM.RESULT FMOD_Studio_EventDescription__FMOD_Studio_EventDescription_GetInstanceList(IntPtr eventdescription, IntPtr[] array, int capacity, out int count)
        {
            var d = D(eventdescription);
            count = 0;
            if (d == null) return Invalid;
            foreach (var i in FmodStudio.InstancesOf(d.Ev)) { if (array == null || count >= capacity || count >= array.Length) break; array[count++] = i.Handle; }
            return Ok;
        }

        public static FM.RESULT FMOD_Studio_EventDescription__FMOD_Studio_EventDescription_LoadSampleData(IntPtr eventdescription) => Ok;
        public static FM.RESULT FMOD_Studio_EventDescription__FMOD_Studio_EventDescription_UnloadSampleData(IntPtr eventdescription) => Ok;
        public static FM.RESULT FMOD_Studio_EventDescription__FMOD_Studio_EventDescription_GetSampleLoadingState(IntPtr eventdescription, out FS.LOADING_STATE state) { state = FS.LOADING_STATE.LOADED; return Ok; }

        public static FM.RESULT FMOD_Studio_EventDescription__FMOD_Studio_EventDescription_ReleaseAllInstances(IntPtr eventdescription)
        {
            var d = D(eventdescription);
            if (d == null) return Invalid;
            foreach (var i in new List<FInstance>(FmodStudio.InstancesOf(d.Ev))) { FmodStudio.Stop(i, true); FmodStudio.Release(i); }
            return Ok;
        }

        public static FM.RESULT FMOD_Studio_EventDescription__FMOD_Studio_EventDescription_SetCallback(IntPtr eventdescription, FS.EVENT_CALLBACK callback, FS.EVENT_CALLBACK_TYPE callbackmask)
        { var d = D(eventdescription); if (d == null) return Invalid; d.Callback = callback; d.Mask = callbackmask; return Ok; }
        public static FM.RESULT FMOD_Studio_EventDescription__FMOD_Studio_EventDescription_GetUserData(IntPtr eventdescription, out IntPtr userdata)
        { var d = D(eventdescription); userdata = d?.UserData ?? IntPtr.Zero; return d != null ? Ok : Invalid; }
        public static FM.RESULT FMOD_Studio_EventDescription__FMOD_Studio_EventDescription_SetUserData(IntPtr eventdescription, IntPtr userdata)
        { var d = D(eventdescription); if (d == null) return Invalid; d.UserData = userdata; return Ok; }

        // ---- EventInstance ----

        static FInstance I(IntPtr h) => FmodStudio.Get<FInstance>(h);

        public static bool FMOD_Studio_EventInstance__FMOD_Studio_EventInstance_IsValid(IntPtr _event) => I(_event) != null;

        public static FM.RESULT FMOD_Studio_EventInstance__FMOD_Studio_EventInstance_GetDescription(IntPtr _event, out IntPtr description)
        { var i = I(_event); description = i != null ? FmodStudio.Desc(i.Def).Handle : IntPtr.Zero; return i != null ? Ok : Invalid; }

        public static FM.RESULT FMOD_Studio_EventInstance__FMOD_Studio_EventInstance_GetVolume_0(IntPtr _event, out float volume, IntPtr zero)
        { var i = I(_event); volume = i?.Volume ?? 0f; return i != null ? Ok : Invalid; }
        public static FM.RESULT FMOD_Studio_EventInstance__FMOD_Studio_EventInstance_GetVolume_1(IntPtr _event, out float volume, out float finalvolume)
        { var i = I(_event); volume = i?.Volume ?? 0f; finalvolume = i != null ? i.Volume * i.Gain3D : 0f; return i != null ? Ok : Invalid; }
        public static FM.RESULT FMOD_Studio_EventInstance__FMOD_Studio_EventInstance_SetVolume(IntPtr _event, float volume)
        { var i = I(_event); if (i == null) return Invalid; i.Volume = Math.Max(0f, volume); return Ok; }
        public static FM.RESULT FMOD_Studio_EventInstance__FMOD_Studio_EventInstance_GetPitch_0(IntPtr _event, out float pitch, IntPtr zero)
        { var i = I(_event); pitch = i?.Pitch ?? 0f; return i != null ? Ok : Invalid; }
        public static FM.RESULT FMOD_Studio_EventInstance__FMOD_Studio_EventInstance_GetPitch_1(IntPtr _event, out float pitch, out float finalpitch)
        { var i = I(_event); pitch = finalpitch = i?.Pitch ?? 0f; return i != null ? Ok : Invalid; }
        public static FM.RESULT FMOD_Studio_EventInstance__FMOD_Studio_EventInstance_SetPitch(IntPtr _event, float pitch)
        { var i = I(_event); if (i == null) return Invalid; i.Pitch = Math.Max(0f, pitch); return Ok; }

        public static FM.RESULT FMOD_Studio_EventInstance__FMOD_Studio_EventInstance_Get3DAttributes(IntPtr _event, out FM.ATTRIBUTES_3D attributes)
        { var i = I(_event); attributes = i?.Attr ?? default; return i != null ? Ok : Invalid; }
        public static FM.RESULT FMOD_Studio_EventInstance__FMOD_Studio_EventInstance_Set3DAttributes(IntPtr _event, ref FM.ATTRIBUTES_3D attributes)
        { var i = I(_event); if (i == null) return Invalid; i.Attr = attributes; i.Has3D = true; return Ok; }

        public static FM.RESULT FMOD_Studio_EventInstance__FMOD_Studio_EventInstance_GetListenerMask(IntPtr _event, out uint mask)
        { var i = I(_event); mask = i?.ListenerMask ?? 0; return i != null ? Ok : Invalid; }
        public static FM.RESULT FMOD_Studio_EventInstance__FMOD_Studio_EventInstance_SetListenerMask(IntPtr _event, uint mask)
        { var i = I(_event); if (i == null) return Invalid; i.ListenerMask = mask; return Ok; }

        public static FM.RESULT FMOD_Studio_EventInstance__FMOD_Studio_EventInstance_GetProperty(IntPtr _event, FS.EVENT_PROPERTY index, out float value)
        {
            var i = I(_event);
            value = -1f;
            if (i == null) return Invalid;
            switch ((int)index)
            {
                case 0: value = i.Priority; break;
                case 3: value = i.MinDistance >= 0 ? i.MinDistance : i.Def.Min; break;
                case 4: value = i.MaxDistance >= 0 ? i.MaxDistance : i.Def.Max; break;
                case 5: value = (float)i.Def.Cooldown; break;
            }
            return Ok;
        }

        public static FM.RESULT FMOD_Studio_EventInstance__FMOD_Studio_EventInstance_SetProperty(IntPtr _event, FS.EVENT_PROPERTY index, float value)
        {
            var i = I(_event);
            if (i == null) return Invalid;
            switch ((int)index)
            {
                case 0: i.Priority = value < 0 ? 128 : (int)value; break;
                case 3: i.MinDistance = value; break;
                case 4: i.MaxDistance = value; break;
            }
            return Ok;
        }

        public static FM.RESULT FMOD_Studio_EventInstance__FMOD_Studio_EventInstance_GetPaused(IntPtr _event, out bool paused)
        { var i = I(_event); paused = i?.Paused ?? false; return i != null ? Ok : Invalid; }
        public static FM.RESULT FMOD_Studio_EventInstance__FMOD_Studio_EventInstance_SetPaused(IntPtr _event, bool paused)
        { var i = I(_event); if (i == null) return Invalid; i.Paused = paused; return Ok; }

        public static FM.RESULT FMOD_Studio_EventInstance__FMOD_Studio_EventInstance_Start(IntPtr _event)
        { var i = I(_event); if (i == null) return Invalid; FmodStudio.Start(i); return Ok; }
        public static FM.RESULT FMOD_Studio_EventInstance__FMOD_Studio_EventInstance_Stop(IntPtr _event, FS.STOP_MODE mode)
        { var i = I(_event); if (i == null) return Invalid; FmodStudio.Stop(i, mode == FS.STOP_MODE.IMMEDIATE); return Ok; }

        public static FM.RESULT FMOD_Studio_EventInstance__FMOD_Studio_EventInstance_GetTimelinePosition(IntPtr _event, out int position)
        {
            var i = I(_event);
            position = i?.Root != null ? (int)Math.Round(i.Root.Pos * 1000) : 0;
            return i != null ? Ok : Invalid;
        }

        public static FM.RESULT FMOD_Studio_EventInstance__FMOD_Studio_EventInstance_SetTimelinePosition(IntPtr _event, int position)
        {
            var i = I(_event);
            if (i == null) return Invalid;
            if (i.Root != null) i.Root.Seek(position / 1000.0);
            else i.PendingSeek = position / 1000.0;
            return Ok;
        }

        public static FM.RESULT FMOD_Studio_EventInstance__FMOD_Studio_EventInstance_GetPlaybackState(IntPtr _event, out FS.PLAYBACK_STATE state)
        { var i = I(_event); state = i?.State ?? FS.PLAYBACK_STATE.STOPPED; return i != null ? Ok : Invalid; }

        public static FM.RESULT FMOD_Studio_EventInstance__FMOD_Studio_EventInstance_Release(IntPtr _event)
        { var i = I(_event); if (i == null) return Invalid; FmodStudio.Release(i); return Ok; }

        public static FM.RESULT FMOD_Studio_EventInstance__FMOD_Studio_EventInstance_IsVirtual(IntPtr _event, out bool virtualstate) { virtualstate = false; return I(_event) != null ? Ok : Invalid; }

        public static FM.RESULT FMOD_Studio_EventInstance__FMOD_Studio_EventInstance_GetParameterByName(IntPtr _event, byte[] name, out float value, out float finalvalue)
        {
            var i = I(_event);
            value = finalvalue = i != null ? FmodStudio.GetParameter(i, FmodStudio.Utf8(name)) : 0f;
            return i != null ? Ok : Invalid;
        }

        public static FM.RESULT FMOD_Studio_EventInstance__FMOD_Studio_EventInstance_SetParameterByName(IntPtr _event, byte[] name, float value, bool ignoreseekspeed)
        {
            var i = I(_event);
            if (i == null) return Invalid;
            string n = FmodStudio.Utf8(name);
            if (FmodStudio.Param(n) == null) return NotFound;
            FmodStudio.SetParameter(i, n, value, ignoreseekspeed);
            return Ok;
        }

        public static FM.RESULT FMOD_Studio_EventInstance__FMOD_Studio_EventInstance_SetParameterByNameWithLabel(IntPtr _event, byte[] name, byte[] label, bool ignoreseekspeed)
        {
            var i = I(_event);
            if (i == null) return Invalid;
            string n = FmodStudio.Utf8(name);
            float v = LabelValue(n, FmodStudio.Utf8(label));
            if (float.IsNaN(v)) return NotFound;
            FmodStudio.SetParameter(i, n, v, ignoreseekspeed);
            return Ok;
        }

        public static FM.RESULT FMOD_Studio_EventInstance__FMOD_Studio_EventInstance_GetParameterByID(IntPtr _event, FS.PARAMETER_ID id, out float value, out float finalvalue)
        {
            var i = I(_event);
            string n = FmodStudio.ParamName(id.data1);
            value = finalvalue = i != null && n != null ? FmodStudio.GetParameter(i, n) : 0f;
            return i == null ? Invalid : n == null ? NotFound : Ok;
        }

        public static FM.RESULT FMOD_Studio_EventInstance__FMOD_Studio_EventInstance_SetParameterByID(IntPtr _event, FS.PARAMETER_ID id, float value, bool ignoreseekspeed)
        {
            var i = I(_event);
            string n = FmodStudio.ParamName(id.data1);
            if (i == null) return Invalid;
            if (n == null) return NotFound;
            FmodStudio.SetParameter(i, n, value, ignoreseekspeed);
            return Ok;
        }

        public static FM.RESULT FMOD_Studio_EventInstance__FMOD_Studio_EventInstance_SetParameterByIDWithLabel(IntPtr _event, FS.PARAMETER_ID id, byte[] label, bool ignoreseekspeed)
        {
            var i = I(_event);
            string n = FmodStudio.ParamName(id.data1);
            if (i == null) return Invalid;
            float v = LabelValue(n, FmodStudio.Utf8(label));
            if (float.IsNaN(v)) return NotFound;
            FmodStudio.SetParameter(i, n, v, ignoreseekspeed);
            return Ok;
        }

        public static FM.RESULT FMOD_Studio_EventInstance__FMOD_Studio_EventInstance_SetParametersByIDs(IntPtr _event, FS.PARAMETER_ID[] ids, float[] values, int count, bool ignoreseekspeed)
        {
            var i = I(_event);
            if (i == null) return Invalid;
            for (int k = 0; k < count && k < ids.Length && k < values.Length; k++)
            {
                string n = FmodStudio.ParamName(ids[k].data1);
                if (n != null) FmodStudio.SetParameter(i, n, values[k], ignoreseekspeed);
            }
            return Ok;
        }

        /// <summary>Sustain points are not converted: an event's cursor never waits at one, so there is nothing to release.</summary>
        public static FM.RESULT FMOD_Studio_EventInstance__FMOD_Studio_EventInstance_KeyOff(IntPtr _event) => I(_event) != null ? Ok : Invalid;

        public static FM.RESULT FMOD_Studio_EventInstance__FMOD_Studio_EventInstance_SetCallback(IntPtr _event, FS.EVENT_CALLBACK callback, FS.EVENT_CALLBACK_TYPE callbackmask)
        { var i = I(_event); if (i == null) return Invalid; i.Callback = callback; i.Mask = callbackmask; return Ok; }
        public static FM.RESULT FMOD_Studio_EventInstance__FMOD_Studio_EventInstance_GetUserData(IntPtr _event, out IntPtr userdata)
        { var i = I(_event); userdata = i?.UserData ?? IntPtr.Zero; return i != null ? Ok : Invalid; }
        public static FM.RESULT FMOD_Studio_EventInstance__FMOD_Studio_EventInstance_SetUserData(IntPtr _event, IntPtr userdata)
        { var i = I(_event); if (i == null) return Invalid; i.UserData = userdata; return Ok; }

        // ---- Bus ----

        static FBusState B(IntPtr h) => FmodStudio.Get<FBusState>(h);

        public static bool FMOD_Studio_Bus__FMOD_Studio_Bus_IsValid(IntPtr bus) => B(bus) != null;
        public static FM.RESULT FMOD_Studio_Bus__FMOD_Studio_Bus_GetID(IntPtr bus, out FM.GUID id) { var b = B(bus); id = b != null ? FmodStudio.ToGuid(b.Id) : default; return b != null ? Ok : Invalid; }
        public static FM.RESULT FMOD_Studio_Bus__FMOD_Studio_Bus_GetPath(IntPtr bus, IntPtr path, int size, out int retrieved)
        { var b = B(bus); if (b == null) { retrieved = 0; return Invalid; } return FmodStudio.WriteString(b.Path ?? "", path, size, out retrieved); }
        public static FM.RESULT FMOD_Studio_Bus__FMOD_Studio_Bus_GetVolume(IntPtr bus, out float volume, out float finalvolume)
        { var b = B(bus); volume = b?.Volume ?? 0f; finalvolume = b != null && !b.Mute ? b.Volume : 0f; return b != null ? Ok : Invalid; }
        public static FM.RESULT FMOD_Studio_Bus__FMOD_Studio_Bus_SetVolume(IntPtr bus, float volume) { var b = B(bus); if (b == null) return Invalid; b.Volume = Math.Max(0f, volume); return Ok; }
        public static FM.RESULT FMOD_Studio_Bus__FMOD_Studio_Bus_GetPaused(IntPtr bus, out bool paused) { var b = B(bus); paused = b?.Paused ?? false; return b != null ? Ok : Invalid; }
        public static FM.RESULT FMOD_Studio_Bus__FMOD_Studio_Bus_SetPaused(IntPtr bus, bool paused) { var b = B(bus); if (b == null) return Invalid; b.Paused = paused; return Ok; }
        public static FM.RESULT FMOD_Studio_Bus__FMOD_Studio_Bus_GetMute(IntPtr bus, out bool mute) { var b = B(bus); mute = b?.Mute ?? false; return b != null ? Ok : Invalid; }
        public static FM.RESULT FMOD_Studio_Bus__FMOD_Studio_Bus_SetMute(IntPtr bus, bool mute) { var b = B(bus); if (b == null) return Invalid; b.Mute = mute; return Ok; }
        public static FM.RESULT FMOD_Studio_Bus__FMOD_Studio_Bus_StopAllEvents(IntPtr bus, FS.STOP_MODE mode)
        { var b = B(bus); if (b == null) return Invalid; FmodStudio.StopBus(b, mode == FS.STOP_MODE.IMMEDIATE); return Ok; }

        // ---- VCA ----

        static FVca V(IntPtr h) => FmodStudio.Get<FVca>(h);

        public static bool FMOD_Studio_VCA__FMOD_Studio_VCA_IsValid(IntPtr vca) => V(vca) != null;
        public static FM.RESULT FMOD_Studio_VCA__FMOD_Studio_VCA_GetID(IntPtr vca, out FM.GUID id) { var v = V(vca); id = v != null ? FmodStudio.ToGuid(v.Id) : default; return v != null ? Ok : Invalid; }
        public static FM.RESULT FMOD_Studio_VCA__FMOD_Studio_VCA_GetPath(IntPtr vca, IntPtr path, int size, out int retrieved)
        { var v = V(vca); if (v == null) { retrieved = 0; return Invalid; } return FmodStudio.WriteString(v.Path ?? "", path, size, out retrieved); }
        public static FM.RESULT FMOD_Studio_VCA__FMOD_Studio_VCA_GetVolume(IntPtr vca, out float volume, out float finalvolume)
        { var v = V(vca); volume = finalvolume = v?.Volume ?? 0f; return v != null ? Ok : Invalid; }
        public static FM.RESULT FMOD_Studio_VCA__FMOD_Studio_VCA_SetVolume(IntPtr vca, float volume) { var v = V(vca); if (v == null) return Invalid; v.Volume = volume; return Ok; }

        // ---- Bank ----

        static FBankHandle K(IntPtr h) => FmodStudio.Get<FBankHandle>(h);

        public static bool FMOD_Studio_Bank__FMOD_Studio_Bank_IsValid(IntPtr bank) => K(bank) != null;
        public static FM.RESULT FMOD_Studio_Bank__FMOD_Studio_Bank_GetID(IntPtr bank, out FM.GUID id)
        {
            var k = K(bank);
            string g = k != null ? FmodStudio.IdOf("bank:/" + k.Name) : null;
            id = g != null ? FmodStudio.ToGuid(g) : default;
            return k != null ? Ok : Invalid;
        }
        public static FM.RESULT FMOD_Studio_Bank__FMOD_Studio_Bank_GetPath(IntPtr bank, IntPtr path, int size, out int retrieved)
        { var k = K(bank); if (k == null) { retrieved = 0; return Invalid; } return FmodStudio.WriteString("bank:/" + k.Name, path, size, out retrieved); }
        public static FM.RESULT FMOD_Studio_Bank__FMOD_Studio_Bank_Unload(IntPtr bank) { var k = K(bank); if (k == null) return Invalid; FmodStudio.UnloadBank(k); return Ok; }
        public static FM.RESULT FMOD_Studio_Bank__FMOD_Studio_Bank_LoadSampleData(IntPtr bank) => K(bank) != null ? Ok : Invalid;
        public static FM.RESULT FMOD_Studio_Bank__FMOD_Studio_Bank_UnloadSampleData(IntPtr bank) => K(bank) != null ? Ok : Invalid;
        public static FM.RESULT FMOD_Studio_Bank__FMOD_Studio_Bank_GetLoadingState(IntPtr bank, out FS.LOADING_STATE state)
        { var k = K(bank); state = k != null ? FS.LOADING_STATE.LOADED : FS.LOADING_STATE.UNLOADED; return k != null ? Ok : Invalid; }
        public static FM.RESULT FMOD_Studio_Bank__FMOD_Studio_Bank_GetSampleLoadingState(IntPtr bank, out FS.LOADING_STATE state)
        { var k = K(bank); state = k != null ? FS.LOADING_STATE.LOADED : FS.LOADING_STATE.UNLOADED; return k != null ? Ok : Invalid; }
        public static FM.RESULT FMOD_Studio_Bank__FMOD_Studio_Bank_GetEventCount(IntPtr bank, out int count)
        { var k = K(bank); count = k?.Data?.Events.Count ?? 0; return k != null ? Ok : Invalid; }
        public static FM.RESULT FMOD_Studio_Bank__FMOD_Studio_Bank_GetEventList(IntPtr bank, IntPtr[] array, int capacity, out int count)
        {
            var k = K(bank);
            count = 0;
            if (k == null) return Invalid;
            if (k.Data != null)
                foreach (string id in k.Data.Events.Ids())
                {
                    if (array == null || count >= capacity || count >= array.Length) break;
                    if (k.Data.Events.TryGetValue(id, out var e)) array[count++] = FmodStudio.Desc(e).Handle;
                }
            return Ok;
        }
        public static FM.RESULT FMOD_Studio_Bank__FMOD_Studio_Bank_GetBusCount(IntPtr bank, out int count) { count = 0; return K(bank) != null ? Ok : Invalid; }
        public static FM.RESULT FMOD_Studio_Bank__FMOD_Studio_Bank_GetBusList(IntPtr bank, IntPtr[] array, int capacity, out int count) { count = 0; return K(bank) != null ? Ok : Invalid; }
        public static FM.RESULT FMOD_Studio_Bank__FMOD_Studio_Bank_GetVCACount(IntPtr bank, out int count) { count = 0; return K(bank) != null ? Ok : Invalid; }
        public static FM.RESULT FMOD_Studio_Bank__FMOD_Studio_Bank_GetVCAList(IntPtr bank, IntPtr[] array, int capacity, out int count) { count = 0; return K(bank) != null ? Ok : Invalid; }
        public static FM.RESULT FMOD_Studio_Bank__FMOD_Studio_Bank_GetUserData(IntPtr bank, out IntPtr userdata) { var k = K(bank); userdata = k?.UserData ?? IntPtr.Zero; return k != null ? Ok : Invalid; }
        public static FM.RESULT FMOD_Studio_Bank__FMOD_Studio_Bank_SetUserData(IntPtr bank, IntPtr userdata) { var k = K(bank); if (k == null) return Invalid; k.UserData = userdata; return Ok; }
    }
}
