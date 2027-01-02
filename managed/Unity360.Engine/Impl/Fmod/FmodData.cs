using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace Unity360.Engine.Fmod
{
    /// <summary>
    /// A small JSON reader for the converted FMOD programs (tools/convert_fmod.py): objects as
    /// Dictionary&lt;string, object&gt;, arrays as List&lt;object&gt;, numbers as double.
    /// </summary>
    static class FJson
    {
        public static object Parse(string s)
        {
            int i = 0;
            var v = Value(s, ref i);
            return v;
        }

        static void Ws(string s, ref int i) { while (i < s.Length && s[i] <= ' ') i++; }

        static object Value(string s, ref int i)
        {
            Ws(s, ref i);
            char c = s[i];
            if (c == '{')
            {
                i++;
                var d = new Dictionary<string, object>();
                Ws(s, ref i);
                if (s[i] == '}') { i++; return d; }
                while (true)
                {
                    Ws(s, ref i);
                    string k = Str(s, ref i);
                    Ws(s, ref i);
                    i++;   // ':'
                    d[k] = Value(s, ref i);
                    Ws(s, ref i);
                    if (s[i++] == '}') return d;
                }
            }
            if (c == '[')
            {
                i++;
                var l = new List<object>();
                Ws(s, ref i);
                if (s[i] == ']') { i++; return l; }
                while (true)
                {
                    l.Add(Value(s, ref i));
                    Ws(s, ref i);
                    if (s[i++] == ']') return l;
                }
            }
            if (c == '"') return Str(s, ref i);
            if (c == 't') { i += 4; return true; }
            if (c == 'f') { i += 5; return false; }
            if (c == 'n') { i += 4; return null; }
            int start = i;
            while (i < s.Length && (char.IsDigit(s[i]) || s[i] == '-' || s[i] == '+' || s[i] == '.' || s[i] == 'e' || s[i] == 'E')) i++;
            return double.Parse(s.AsSpan(start, i - start), NumberStyles.Float, CultureInfo.InvariantCulture);
        }

        static string Str(string s, ref int i)
        {
            i++;   // '"'
            int start = i;
            while (s[i] != '"' && s[i] != '\\') i++;
            if (s[i] == '"') { string r = s.Substring(start, i - start); i++; return r; }
            var sb = new StringBuilder(s, start, i - start, i - start + 16);
            while (s[i] != '"')
            {
                char c = s[i++];
                if (c != '\\') { sb.Append(c); continue; }
                char e = s[i++];
                switch (e)
                {
                    case 'n': sb.Append('\n'); break;
                    case 't': sb.Append('\t'); break;
                    case 'r': sb.Append('\r'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case 'u': sb.Append((char)int.Parse(s.AsSpan(i, 4), NumberStyles.HexNumber)); i += 4; break;
                    default: sb.Append(e); break;
                }
            }
            i++;
            return sb.ToString();
        }

        public static Dictionary<string, object> Obj(object o, string k) => (o as Dictionary<string, object>) != null && ((Dictionary<string, object>)o).TryGetValue(k, out var v) ? v as Dictionary<string, object> : null;
        public static List<object> Arr(object o, string k) => (o as Dictionary<string, object>) != null && ((Dictionary<string, object>)o).TryGetValue(k, out var v) ? v as List<object> : null;
        public static double Num(object o, string k, double def = 0) => o is Dictionary<string, object> d && d.TryGetValue(k, out var v) && v is double x ? x : def;
        public static string Str(object o, string k) => o is Dictionary<string, object> d && d.TryGetValue(k, out var v) ? v as string : null;
        public static bool Bool(object o, string k) => o is Dictionary<string, object> d && d.TryGetValue(k, out var v) && v is bool b && b;
        public static double N(object v) => v is double x ? x : 0;
    }

    sealed class FParam
    {
        public string Name;
        public float Min, Max, Default, SeekSpeed, SeekSpeedDown;
        public string[] Labels = Array.Empty<string>();
        public string Auto;
        public bool Discrete => Labels.Length > 0;

        public static FParam Read(string name, object p)
        {
            var labels = FJson.Arr(p, "labels");
            var fp = new FParam
            {
                Name = name, Min = (float)FJson.Num(p, "minimum"), Max = (float)FJson.Num(p, "maximum"), Default = (float)FJson.Num(p, "defaultValue"),
                SeekSpeed = (float)FJson.Num(p, "seekSpeed"), SeekSpeedDown = (float)FJson.Num(p, "seekSpeedDown"), Auto = FJson.Str(p, "auto"),
            };
            if (labels != null) { fp.Labels = new string[labels.Count]; for (int i = 0; i < labels.Count; i++) fp.Labels[i] = labels[i] as string ?? ""; }
            return fp;
        }
    }

    /// <summary>A curve's points: x (seconds on a timeline, or the parameter's value), y, shape, type.</summary>
    sealed class FCurve
    {
        public double[] X;
        public float[] Y, Shape;
        public int[] Type;

        public static FCurve Read(List<object> pts)
        {
            if (pts == null || pts.Count == 0) return null;
            var c = new FCurve { X = new double[pts.Count], Y = new float[pts.Count], Shape = new float[pts.Count], Type = new int[pts.Count] };
            for (int i = 0; i < pts.Count; i++)
            {
                var p = (List<object>)pts[i];
                c.X[i] = FJson.N(p[0]); c.Y[i] = (float)FJson.N(p[1]); c.Shape[i] = (float)FJson.N(p[2]); c.Type[i] = (int)FJson.N(p[3]);
            }
            return c;
        }

        /// <summary>Studio's curve at x (events.cpp curve_value: a discrete parameter's steps, shaped segments).</summary>
        public float At(double x, float fallback)
        {
            int n = X.Length;
            if (n == 0) return fallback;
            if (x <= X[0]) return Y[0];
            for (int i = 1; i < n; i++)
            {
                double a = X[i - 1], b = X[i];
                if (x > b) continue;
                float t = b > a ? (float)((x - a) / (b - a)) : 1f;
                if (Type[i - 1] == 3) t = 0f;
                else
                {
                    float shape = Shape[i - 1];
                    if (shape > 0) t = MathF.Pow(t, 1 + shape * 4);
                    else if (shape < 0) t = 1 - MathF.Pow(1 - t, 1 - shape * 4);
                }
                return Y[i - 1] + (Y[i] - Y[i - 1]) * t;
            }
            return Y[n - 1];
        }
    }

    sealed class FControl { public int Property; public string Parameter; public FCurve Points; }

    sealed class FMod
    {
        public string Kind;
        public int Property;
        public float Amount, Initial, Peak, Sustain;
        public double Attack, Hold, Decay, Release;   // seconds
    }

    sealed class FCond { public string Param; public double Min, Max; }

    sealed class FSample
    {
        public string Clip;
        public long Frames;
        public int Rate, Channels;
        public long LoopStart, LoopEnd;
        public bool Stream;
        public Audio.Clip AudioClip;
    }

    abstract class FProps
    {
        public FControl[] Controls = Array.Empty<FControl>();
        public FMod[] Mods = Array.Empty<FMod>();
        public bool HasProps => Controls.Length > 0 || Mods.Length > 0;

        protected void ReadProps(object o)
        {
            var cs = FJson.Arr(o, "controls");
            if (cs != null)
            {
                var list = new List<FControl>();
                foreach (var c in cs)
                {
                    var pts = FCurve.Read(FJson.Arr(c, "points"));
                    if (pts != null) list.Add(new FControl { Property = (int)FJson.Num(c, "property"), Parameter = FJson.Str(c, "parameter") ?? "", Points = pts });
                }
                Controls = list.ToArray();
            }
            var ms = FJson.Arr(o, "mods");
            if (ms != null)
            {
                var list = new List<FMod>();
                foreach (var m in ms)
                    list.Add(new FMod
                    {
                        Kind = FJson.Str(m, "kind"), Property = (int)FJson.Num(m, "property"), Amount = (float)FJson.Num(m, "amount"),
                        Initial = (float)FJson.Num(m, "initialValue"), Peak = (float)FJson.Num(m, "peakValue"), Sustain = (float)FJson.Num(m, "sustainValue"),
                        Attack = FJson.Num(m, "attackTime") / 1000, Hold = FJson.Num(m, "holdTime") / 1000, Decay = FJson.Num(m, "decayTime") / 1000,
                        Release = FJson.Num(m, "releaseTime") / 1000,
                    });
                Mods = list.ToArray();
            }
        }

        public double ReleaseLength()
        {
            double d = 0;
            foreach (var m in Mods) if (m.Kind == "ADSR" && m.Release > d) d = m.Release;
            return d;
        }
    }

    sealed class FEntry { public string Guid; public float Weight; }

    enum NodeKind { Other, Waveform, Multi, Event, Command, Scatterer, Silence }

    sealed class FNode : FProps
    {
        public string Id;
        public NodeKind Kind;
        public float Volume, Pitch, Chance = 100, DelayMin, DelayMax;
        public string Bus;
        public int Loops, Flags;
        public double Offset, Seek, SeekPercent, Duration;
        public FCond[] Conditions = Array.Empty<FCond>();
        public FSample Sample;
        public string Mode;
        public FEntry[] Entries = Array.Empty<FEntry>();
        public float SpawnMin, SpawnMax;
        public int Polyphony = 1, Count = -1;
        public string EventId;
        public KeyValuePair<string, float>[] Params = Array.Empty<KeyValuePair<string, float>>();
        public int Command;
        public string Target;
        public float Value;

        public static FNode Read(string id, object o)
        {
            var n = new FNode { Id = id };
            n.Kind = FJson.Str(o, "kind") switch
            {
                "waveform" => NodeKind.Waveform, "multi" => NodeKind.Multi, "event" => NodeKind.Event, "command" => NodeKind.Command,
                "scatterer" => NodeKind.Scatterer, "silence" => NodeKind.Silence, _ => NodeKind.Other,
            };
            n.Volume = (float)FJson.Num(o, "volume"); n.Pitch = (float)FJson.Num(o, "pitch");
            n.Bus = SharedStrings.Name(FJson.Str(o, "bus"));
            n.Loops = (int)FJson.Num(o, "loops"); n.Flags = (int)FJson.Num(o, "flags");
            n.Chance = (float)FJson.Num(o, "chance", 100);
            var delay = FJson.Arr(o, "delay");
            if (delay != null) { n.DelayMin = (float)FJson.N(delay[0]); n.DelayMax = (float)FJson.N(delay[1]); }
            n.Offset = FJson.Num(o, "offset"); n.Seek = FJson.Num(o, "seek"); n.SeekPercent = FJson.Num(o, "seek_percent");
            n.Duration = FJson.Num(o, "duration");
            n.Conditions = ReadConditions(FJson.Arr(o, "conditions"));
            var s = FJson.Obj(o, "sample");
            if (s != null)
                n.Sample = new FSample
                {
                    Clip = SharedStrings.Name(FJson.Str(s, "path")), Frames = (long)FJson.Num(s, "frames"), Rate = (int)FJson.Num(s, "rate", 48000),
                    Channels = (int)FJson.Num(s, "channels", 1), LoopStart = (long)FJson.Num(s, "loop_start"), LoopEnd = (long)FJson.Num(s, "loop_end"),
                    Stream = FJson.Bool(s, "stream"),
                };
            n.Mode = SharedStrings.Name(FJson.Str(o, "mode"));
            var es = FJson.Arr(o, "entries");
            if (es != null)
            {
                n.Entries = new FEntry[es.Count];
                for (int i = 0; i < es.Count; i++) n.Entries[i] = new FEntry { Guid = SharedStrings.Name(FJson.Str(es[i], "guid")), Weight = (float)FJson.Num(es[i], "weight", 1) };
            }
            var spawn = FJson.Arr(o, "spawn");
            if (spawn != null) { n.SpawnMin = (float)FJson.N(spawn[0]); n.SpawnMax = (float)FJson.N(spawn[1]); }
            n.Polyphony = (int)FJson.Num(o, "polyphony", 1);
            n.Count = (int)FJson.Num(o, "count", -1);
            n.EventId = FJson.Str(o, "event");
            var ps = FJson.Obj(o, "params");
            if (ps != null)
            {
                var list = new List<KeyValuePair<string, float>>();
                foreach (var kv in ps) list.Add(new KeyValuePair<string, float>(kv.Key, (float)FJson.N(kv.Value)));
                n.Params = list.ToArray();
            }
            n.Command = (int)FJson.Num(o, "command");
            n.Target = FJson.Str(o, "target");
            n.Value = (float)FJson.Num(o, "value");
            n.ReadProps(o);
            return n;
        }

        public static FCond[] ReadConditions(List<object> cs)
        {
            if (cs == null || cs.Count == 0) return Array.Empty<FCond>();
            var r = new FCond[cs.Count];
            for (int i = 0; i < cs.Count; i++)
            {
                var c = (List<object>)cs[i];
                r[i] = new FCond { Param = c[0] as string ?? "", Min = FJson.N(c[1]), Max = FJson.N(c[2]) };
            }
            return r;
        }
    }

    sealed class FBus : FProps
    {
        public string Id, Parent;
        public float Volume, Pitch;

        public static FBus Read(string id, object o)
        {
            var b = new FBus { Id = id, Parent = SharedStrings.Name(FJson.Str(o, "parent")), Volume = (float)FJson.Num(o, "volume"), Pitch = (float)FJson.Num(o, "pitch") };
            b.ReadProps(o);
            return b;
        }
    }

    sealed class FBox { public string Id; public double At, Length; public bool Locked; }

    sealed class FTransition
    {
        public double At, End, To, LeadIn, LeadOut, Length, QMultiplier;
        public float Chance;
        public string QUnit;
        public bool OnStop;   // taken once the event is being stopped (Studio's event condition "stopping"): a loop's way to its tail
        public FCond[] Conditions;
        public Dictionary<string, FCurve> SourceFades, DestinationFades;
        public FBox[] Boxes;
    }

    sealed class FTempo { public double At, Bpm, Bar; }

    sealed class FSpatial { public float Min, Max, Pan; public int Rolloff; public bool Override; }

    sealed class FEvent
    {
        public string Id, Path, Bus, Master;
        public FBank Bank;
        public string[] Triggered = Array.Empty<string>(), Parameters = Array.Empty<string>(), ParameterInstruments = Array.Empty<string>();
        public FBox[] Boxes = Array.Empty<FBox>();
        public FTransition[] Transitions = Array.Empty<FTransition>();
        public FTempo[] Tempos = Array.Empty<FTempo>();
        public (double At, string Name)[] Markers = Array.Empty<(double, string)>();
        public double End, Cooldown;
        public int Polyphony;
        public float Min = 1, Max = 20;
        public FSpatial Spatial;
        public bool Snapshot;

        public static FEvent Read(string id, object o, FBank bank)
        {
            var e = new FEvent { Id = id, Bank = bank, Bus = SharedStrings.Name(FJson.Str(o, "bus")), Master = SharedStrings.Name(FJson.Str(o, "master")) };
            e.Triggered = Strings(FJson.Arr(o, "triggered"));
            e.Parameters = Strings(FJson.Arr(o, "parameters"));
            e.ParameterInstruments = Strings(FJson.Arr(o, "parameter_instruments"));
            e.Boxes = ReadBoxes(FJson.Arr(o, "boxes"), false);
            var ts = FJson.Arr(o, "transitions");
            if (ts != null)
            {
                e.Transitions = new FTransition[ts.Count];
                for (int i = 0; i < ts.Count; i++)
                {
                    var t = ts[i];
                    var q = FJson.Obj(t, "quantization");
                    e.Transitions[i] = new FTransition
                    {
                        At = FJson.Num(t, "at"), End = FJson.Num(t, "end"), To = FJson.Num(t, "to"), Chance = (float)FJson.Num(t, "chance", 100),
                        LeadIn = FJson.Num(t, "lead_in"), LeadOut = FJson.Num(t, "lead_out"), Length = FJson.Num(t, "length"),
                        QUnit = FJson.Str(q, "unit") ?? "None", QMultiplier = FJson.Num(q, "multiplier", 1),
                        Conditions = FNode.ReadConditions(FJson.Arr(t, "conditions")), OnStop = FJson.Num(t, "on_stop") != 0,
                        SourceFades = Fades(FJson.Obj(t, "source_fades")), DestinationFades = Fades(FJson.Obj(t, "destination_fades")),
                        Boxes = ReadBoxes(FJson.Arr(t, "boxes"), true),
                    };
                }
            }
            var tempos = FJson.Arr(o, "tempos");
            if (tempos != null)
            {
                e.Tempos = new FTempo[tempos.Count];
                for (int i = 0; i < tempos.Count; i++)
                    e.Tempos[i] = new FTempo { At = FJson.Num(tempos[i], "at"), Bpm = FJson.Num(tempos[i], "bpm", 120), Bar = FJson.Num(tempos[i], "bar", 4) };
            }
            var markers = FJson.Arr(o, "markers");
            if (markers != null)
            {
                e.Markers = new (double, string)[markers.Count];
                for (int i = 0; i < markers.Count; i++) e.Markers[i] = (FJson.Num(markers[i], "at"), FJson.Str(markers[i], "name") ?? "");
                Array.Sort(e.Markers, (a, b) => a.At.CompareTo(b.At));
            }
            e.End = FJson.Num(o, "end");
            e.Polyphony = (int)FJson.Num(o, "polyphony");
            e.Cooldown = FJson.Num(o, "cooldown");
            e.Min = (float)FJson.Num(o, "min", 1); e.Max = (float)FJson.Num(o, "max", 20);
            e.Snapshot = FJson.Bool(o, "snapshot");
            var s = FJson.Obj(o, "3d");
            if (s != null)
                e.Spatial = new FSpatial
                {
                    Min = (float)FJson.Num(s, "min", 1), Max = (float)FJson.Num(s, "max", 20), Pan = (float)FJson.Num(s, "pan", 1),
                    Rolloff = (int)FJson.Num(s, "rolloff"), Override = FJson.Bool(s, "override"),
                };
            return e;
        }

        static string[] Strings(List<object> l)
        {
            if (l == null || l.Count == 0) return Array.Empty<string>();
            var r = new string[l.Count];
            for (int i = 0; i < l.Count; i++) r[i] = l[i] as string ?? "";
            return r;
        }

        static FBox[] ReadBoxes(List<object> l, bool locked)
        {
            if (l == null || l.Count == 0) return Array.Empty<FBox>();
            var r = new FBox[l.Count];
            for (int i = 0; i < l.Count; i++)
                r[i] = new FBox { Id = FJson.Str(l[i], "id"), At = FJson.Num(l[i], "at"), Length = FJson.Num(l[i], "length"), Locked = locked || FJson.Bool(l[i], "locked") };
            return r;
        }

        static Dictionary<string, FCurve> Fades(Dictionary<string, object> o)
        {
            if (o == null || o.Count == 0) return null;
            var d = new Dictionary<string, FCurve>();
            foreach (var kv in o) { var c = FCurve.Read(kv.Value as List<object>); if (c != null) d[kv.Key] = c; }
            return d;
        }

        /// <summary>The event's length in milliseconds (EventDescription.getLength): 0 for an event that loops or never ends on its own.</summary>
        public int LengthMs => (int)Math.Round(End * 1000);
    }

    /// <summary>
    /// A bank's nodes, buses or events, each read from the bank's text when first asked for: only where each one lies is noted
    /// as the bank loads. Whole, DLC1_Env's 1,023 nodes were 4 MB of objects made in the frame of a fight's first hit, for one
    /// sound of them (run 19: 91 ms), and Master's 7,400 took 462 ms.
    /// </summary>
    sealed class FTable<T> where T : class
    {
        readonly byte[] text;
        readonly Func<string, object, T> read;
        readonly Dictionary<ulong, int> at;
        readonly Dictionary<string, T> made = new Dictionary<string, T>();

        public FTable(byte[] text, Dictionary<ulong, int> at, Func<string, object, T> read) { this.text = text; this.at = at; this.read = read; }

        public int Count => at.Count;

        public bool TryGetValue(string id, out T v)
        {
            v = null;
            if (id == null) return false;
            if (made.TryGetValue(id, out v)) return true;
            ulong h = Hash;
            foreach (char c in id) h = (h ^ c) * Prime;
            if (!at.TryGetValue(h, out int p)) return false;
            int end = p;
            FBankText.Skip(text, ref end);
            v = made[id] = read(id, FJson.Parse(Encoding.UTF8.GetString(text, p, end - p)));
            return true;
        }

        /// <summary>Their ids, in the bank's order.</summary>
        public IEnumerable<string> Ids()
        {
            foreach (int p in at.Values)
            {
                int q = p - 2;   // the key's closing quote, before its ':'
                int start = q - 1;
                while (text[start] != '"') start--;
                yield return Encoding.UTF8.GetString(text, start + 1, q - start - 1);
            }
        }

        internal const ulong Hash = 14695981039346656037UL, Prime = 1099511628211UL;
    }

    /// <summary>A converted bank's text (tools/convert_fmod.py writes it without spaces; ids are plain ASCII).</summary>
    static class FBankText
    {
        /// <summary>Past the value at i.</summary>
        public static void Skip(byte[] s, ref int i)
        {
            int depth = 0;
            do
            {
                byte c = s[i++];
                if (c == '"') { while (s[i] != '"') i += s[i] == '\\' ? 2 : 1; i++; }
                else if (c == '{' || c == '[') depth++;
                else if (c == '}' || c == ']') depth--;
                else if (depth == 0) while (i < s.Length && s[i] != ',' && s[i] != '}' && s[i] != ']') i++;   // a number, true, false, null
            } while (depth > 0);
        }

        /// <summary>Where each of the object at i's values starts, by its key's hash; i goes past the object.</summary>
        public static Dictionary<ulong, int> Places(byte[] s, ref int i)
        {
            var d = new Dictionary<ulong, int>();
            i++;
            if (s[i] == '}') { i++; return d; }
            while (true)
            {
                ulong h = Key(s, ref i);
                d[h] = i;
                Skip(s, ref i);
                if (s[i++] == '}') return d;
            }
        }

        /// <summary>The hash of the key at i; i goes past it and its ':'.</summary>
        public static ulong Key(byte[] s, ref int i)
        {
            ulong h = FTable<FNode>.Hash;
            i++;
            while (s[i] != '"') h = (h ^ s[i++]) * FTable<FNode>.Prime;
            i += 2;
            return h;
        }
    }

    sealed class FBank
    {
        public string Name;
        public readonly Dictionary<string, FParam> Params = new Dictionary<string, FParam>();
        public FTable<FNode> Nodes;
        public FTable<FBus> Buses;
        public FTable<FEvent> Events;
        public int References;

        public static FBank Load(string path, string name)
        {
            byte[] text = File.ReadAllBytes(path);
            var b = new FBank { Name = name };
            Dictionary<ulong, int> nodes = null, buses = null, events = null;
            int i = 1;
            while (i < text.Length && text[i] == '"')
            {
                int k = i + 1;
                FBankText.Key(text, ref i);
                switch (Encoding.UTF8.GetString(text, k, i - 2 - k))
                {
                    case "nodes": nodes = FBankText.Places(text, ref i); break;
                    case "buses": buses = FBankText.Places(text, ref i); break;
                    case "events": events = FBankText.Places(text, ref i); break;
                    case "parameters":
                        {
                            int from = i;
                            FBankText.Skip(text, ref i);
                            if (FJson.Parse(Encoding.UTF8.GetString(text, from, i - from)) is Dictionary<string, object> ps)
                                foreach (var kv in ps) b.Params[kv.Key] = FParam.Read(kv.Key, kv.Value);
                            break;
                        }
                    default: FBankText.Skip(text, ref i); break;
                }
                i++;   // ',' or the end's '}'
            }
            var none = new Dictionary<ulong, int>();
            b.Nodes = new FTable<FNode>(text, nodes ?? none, FNode.Read);
            b.Buses = new FTable<FBus>(text, buses ?? none, FBus.Read);
            b.Events = new FTable<FEvent>(text, events ?? none, (id, o) =>
            {
                var e = FEvent.Read(id, o, b);
                e.Path = FmodStudio.PathOf(id);
                return e;
            });
            return b;
        }
    }
}
