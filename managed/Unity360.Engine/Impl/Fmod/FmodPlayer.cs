using System;
using System.Collections.Generic;

namespace Unity360.Engine.Fmod
{
    /// <summary>
    /// A playing sound of an FMOD event: the engine's voice on a hidden AudioSource of its own (no GameObject, so Unity's
    /// 3D and the listener's pause and volume leave it alone), looped as Studio's instrument asks (Spire360's AudioMixer:
    /// a count of loops, -1 for good; finish lets it play to its end), faded out when stopped with a fade.
    /// </summary>
    sealed class FVoice
    {
        public NAudioSource Src;
        public Audio.Voice V;
        public FSample S;
        public int Loops;
        double lastFrame;
        float fadeFrom;
        double fadeLeft, fadeTotal;
        public bool Stopped;
        public float Gain, Ratio = 1f, Pan;

        static readonly List<FVoice> all = new List<FVoice>();
        public static int Count => all.Count;

        public static FVoice Play(FSample s, float gain, float ratio, int loops, long frame, int priority)
        {
            if (s == null || frame >= s.Frames) return null;
            s.AudioClip ??= new Audio.Clip
            {
                Key = s.Clip, Name = s.Clip, Channels = s.Channels, Frequency = s.Rate, Frames = s.Frames,
                Stream = s.Stream || s.Frames > s.Rate * Audio.StreamOver,
            };
            var src = new NAudioSource { IgnoreListenerPause = true, IgnoreListenerVolume = true, Priority = priority, Loop = loops != 0 };
            var fv = new FVoice { Src = src, S = s, Loops = loops, Gain = gain, Ratio = ratio, lastFrame = frame };
            src.Volume = gain; src.Pitch = ratio;
            // started part way through this update's time: it starts that far into the coming mix
            fv.V = Audio.PlayFmod(src, s.AudioClip, frame, FmodStudio.Offset);
            all.Add(fv);
            return fv;
        }

        public bool Playing => !Stopped && Src.Main == V;

        public void Finish() { Loops = 0; Src.Loop = false; }

        public void Stop(double fade)
        {
            if (Stopped) return;
            if (fade <= 0) { Stopped = true; Audio.StopAll(Src); all.Remove(this); return; }
            if (fadeTotal > 0) return;
            fadeFrom = Src.Volume; fadeLeft = fadeTotal = fade;
        }

        public void Levels(float gain, float ratio, float pan) { Gain = gain; Ratio = ratio; Pan = pan; }

        public double Remaining()
        {
            if (Loops < 0) return -1;
            double rate = S.Rate * Math.Max(0.01, Ratio);
            return (S.Frames - V.Frame + Loops * (double)S.Frames) / rate;
        }

        /// <summary>Each voice's loops counted (a wrap moves its frame back), fades stepped and levels set, once a frame.</summary>
        public static void UpdateAll(double dt, bool[] pausedBy = null)
        {
            for (int i = all.Count - 1; i >= 0; i--)
            {
                var v = all[i];
                if (v.Src.Main != v.V) { v.Stopped = true; all.RemoveAt(i); continue; }
                if (v.V.Frame < v.lastFrame && v.Loops > 0 && --v.Loops == 0) v.Src.Loop = false;
                v.lastFrame = v.V.Frame;
                float gain = v.Gain;
                if (v.fadeTotal > 0)
                {
                    v.fadeLeft -= dt;
                    if (v.fadeLeft <= 0) { v.Stopped = true; Audio.StopAll(v.Src); all.RemoveAt(i); continue; }
                    gain = Math.Min(gain, v.fadeFrom) * (float)(v.fadeLeft / v.fadeTotal);
                }
                v.Src.Volume = gain;
                v.Src.Pitch = v.Ratio;
                v.Src.Pan = v.Pan;
            }
        }

        public static void PauseAll(Predicate<FVoice> which, bool paused)
        {
            foreach (var v in all) if (which(v)) Audio.Pause(v.Src, paused);
        }
    }

    /// <summary>
    /// An event's playing program: an event (its timeline, transitions, parameters and the instruments its boxes
    /// trigger) or an instrument (a waveform's voice, a multi's choice, a nested event, a scatterer's spawns, a
    /// command). Spire360's AudioEvents::Impl::Player (engine/audio/events.cpp), which plays the same Studio bank version:
    /// instruments trigger while the playhead is in their box and their conditions hold and untrigger when they stop
    /// holding; volume curves are fader positions (-42 silence); transition timelines fade their own tracks only.
    /// </summary>
    sealed class FPlayer
    {
        const double EPS = 0.0000001;
        const double TICK = 256.0 / Audio.Rate;

        struct Child { public FPlayer P; public int Box; public string Key; }   // box >= 0 timeline, -1 event trigger, -2 parameter, -3 leaving, -4 bridge

        public readonly FInstance Instance;
        public readonly FBank Bank;
        public readonly FEvent Ev;      // an event's
        public readonly FNode Node;     // an instrument's
        public readonly FPlayer Context;
        public readonly bool IsEvent;
        public bool Started, Done, First = true, Releasing, Stopping;
        bool leaving;   // stopped with a transition for it (FTransition.OnStop): the timeline goes on, through that transition
        public FVoice Voice;
        public double Age, Pos, Delay, Cutoff = -1, ReleaseAt, ReleaseTime, NextSpawn;
        float gainDb, pitchSt;
        double bridgeStart, fadeIn;
        FTransition bridge;
        Dictionary<string, FCurve> fadeCurves;
        FPlayer fadeOwner;
        double fadeStart, sourceTimeline = -1;
        bool destinationStarted, transitionRelease;
        int repeats, spawnCount;
        public string Key;
        readonly List<Child> children = new List<Child>();
        readonly Dictionary<string, float> values = new Dictionary<string, float>();
        readonly Dictionary<string, float> targets = new Dictionary<string, float>();
        readonly Dictionary<string, bool> enabled = new Dictionary<string, bool>();
        readonly Dictionary<int, bool> transitions = new Dictionary<int, bool>();
        float[] randoms;
        bool[] drawn;
        double[] boxAt, boxEnd;
        string[] boxKeys;
        bool untriggered, locked;
        int markerAt;
        List<(FBus Bus, float[] Randoms, bool[] Drawn)> chain;

        public FPlayer(FInstance inst, FBank bank, FEvent ev, FNode node, FPlayer ctx, string key)
        {
            Instance = inst; Bank = bank; Ev = ev; Node = node; Context = ctx; IsEvent = ev != null; Key = key;
            bank.References++;
            if (IsEvent)
            {
                int nb = ev.Boxes.Length;
                boxAt = new double[nb]; boxEnd = new double[nb]; boxKeys = new string[nb];
                for (int i = 0; i < nb; i++) { boxAt[i] = ev.Boxes[i].At; boxEnd[i] = ev.Boxes[i].At + ev.Boxes[i].Length; boxKeys[i] = "box:" + i; }
                foreach (var n in ev.Parameters)
                {
                    values[n] = ctx != null ? ctx.Parameter(n) : Bank.Params.TryGetValue(n, out var p) ? p.Default : 0f;
                    if (ctx != null) targets[n] = ctx.DesiredParameter(n);
                }
            }
            else
            {
                repeats = node.Loops;
                Delay = FmodStudio.Range(node.DelayMin, node.DelayMax);
                gainDb = node.Volume; pitchSt = node.Pitch;
            }
        }

        public void Destroy() { Clear(0); Voice?.Stop(0); Voice = null; Bank.References--; }

        void Clear(double fade)
        {
            foreach (var c in children) { c.P.Detach(fade); c.P.Destroy(); }
            children.Clear();
        }

        public void Detach(double fade)
        {
            if (Voice != null) { Voice.Stop(fade); Voice = null; }
            foreach (var c in children) c.P.Detach(fade);
        }

        public bool HasChildren => children.Count > 0;

        // ---- parameters ----

        public float Parameter(string name)
        {
            if (FmodStudio.Globals.TryGetValue(name, out var g)) return g;
            if (Bank.Params.TryGetValue(name, out var p) && p.Auto == "distance") return Instance?.Distance ?? 0f;
            if (values.TryGetValue(name, out var v)) return v;
            if (Context != null) return Context.Parameter(name);
            return p != null ? p.Default : 0f;
        }

        float DesiredParameter(string name)
        {
            if (targets.TryGetValue(name, out var t)) return t;
            return Context != null ? Context.DesiredParameter(name) : Parameter(name);
        }

        public void SetParameter(string name, float value, bool ignoreSeek = false)
        {
            if (Bank.Params.TryGetValue(name, out var p)) value = Math.Clamp(value, Math.Min(p.Min, p.Max), Math.Max(p.Min, p.Max));
            if (IsEvent && values.ContainsKey(name))
            {
                if (p != null && p.SeekSpeed > 0 && !ignoreSeek) targets[name] = value;
                else { values[name] = value; targets.Remove(name); }
            }
            foreach (var c in children) c.P.SetParameter(name, value, ignoreSeek);
        }

        public void SetValue(string name, float value) => values[name] = value;

        bool Matches(FCond[] conds)
        {
            int n = conds.Length;
            if (n == 0) return true;
            // repeated ranges of the same parameter are alternatives: each parameter needs one of its ranges
            for (int i = 0; i < n; i++)
            {
                string name = conds[i].Param;
                bool seen = false;
                for (int j = 0; j < i && !seen; j++) seen = conds[j].Param == name;
                if (seen) continue;
                float value = Parameter(name);
                // a discrete (labeled) parameter's value k is the range k..k+1, its end excluded; a continuous one's
                // range includes both ends
                bool discrete = Bank.Params.TryGetValue(name, out var p) && p.Discrete;
                bool hit = false;
                for (int j = i; j < n && !hit; j++)
                    if (conds[j].Param == name)
                        hit = value + EPS >= conds[j].Min && (discrete ? value + EPS < conds[j].Max : value <= conds[j].Max + EPS);
                if (!hit) return false;
            }
            return true;
        }

        double TimelinePosition()
        {
            if (sourceTimeline >= 0 && fadeOwner != null) return sourceTimeline + fadeOwner.Age - fadeStart;
            return IsEvent ? Pos : Context != null ? Context.TimelinePosition() : Age;
        }

        // ---- levels ----

        void Properties(FProps d, ref float[] rnd, ref bool[] drw, ref float db, ref float st)
        {
            float dbMod = 0, stMod = 0;
            var mods = d.Mods;
            for (int i = 0; i < mods.Length; i++)
            {
                var m = mods[i];
                if (m.Property != 0 && m.Property != 1) continue;
                float value = 0;
                if (m.Kind == "Random")
                {
                    if (rnd == null) { rnd = new float[mods.Length]; drw = new bool[mods.Length]; }
                    if (!drw[i])
                    {
                        // Studio's normalized pitch randomizer spans 48 semitones
                        float amount = m.Amount * (m.Property == 1 ? 0.48f : 0.8f);
                        rnd[i] = FmodStudio.Range(-amount, amount);
                        drw[i] = true;
                    }
                    value = rnd[i];
                }
                else if (m.Kind == "ADSR")
                {
                    double t = Age - Delay, a = m.Attack, h = m.Hold, dec = m.Decay;
                    if (a > 0 && t < a) value = m.Initial + (m.Peak - m.Initial) * (float)(t / a);
                    else if (t < a + h) value = m.Peak;
                    else if (dec > 0 && t < a + h + dec) value = m.Peak + (m.Sustain - m.Peak) * (float)((t - a - h) / dec);
                    else value = m.Sustain;
                }
                if (m.Property == 0) dbMod += value; else stMod += value;
            }
            foreach (var c in d.Controls)
            {
                double x = string.IsNullOrEmpty(c.Parameter) ? TimelinePosition() : Parameter(c.Parameter);
                float value = c.Points.At(x, 0);
                if (c.Property == 0) db = FaderDb(value); else st = value;
            }
            db += dbMod; st += stMod;
        }

        /// <summary>Studio's volume fader taper: an automation curve's values are fader positions, -42 the bottom (silence).</summary>
        static float FaderDb(float position)
        {
            if (position >= -20) return position;
            if (position <= -42) return -80;
            ReadOnlySpan<float> x = stackalloc float[] { -42, -39, -36, -32, -27, -20 };
            ReadOnlySpan<float> y = stackalloc float[] { -80, -60, -50, -40, -30, -20 };
            for (int i = 1; i < 6; i++)
                if (position <= x[i]) return y[i - 1] + (y[i] - y[i - 1]) * (position - x[i - 1]) / (x[i] - x[i - 1]);
            return position;
        }

        void BuildChain()
        {
            chain = new List<(FBus, float[], bool[])>();
            string bus = IsEvent ? Ev.Bus : Node.Bus;
            for (int depth = 0; depth <= 24 && bus != null; depth++)
            {
                var b = FmodStudio.FindBus(Bank, bus);
                if (b == null) return;
                chain.Add((b, null, null));
                bus = b.Parent;
            }
        }

        /// <summary>The bus chain's volume and pitch, a transition's fade curve on its first bus, and the game's bus
        /// volumes and mutes (Bus.setVolume).</summary>
        void ChainLevels(ref float db, ref float st, ref float gain)
        {
            if (chain == null) BuildChain();
            var fade = this;
            while (fade != null && fade.fadeCurves == null) fade = fade.Context;
            for (int i = 0; i < chain.Count; i++)
            {
                var step = chain[i];
                float busDb = step.Bus.Volume, busPitch = step.Bus.Pitch;
                if (step.Bus.HasProps)
                {
                    var r = step.Randoms; var dr = step.Drawn;
                    Properties(step.Bus, ref r, ref dr, ref busDb, ref busPitch);
                    if (r != step.Randoms) chain[i] = (step.Bus, r, dr);
                }
                db += busDb; st += busPitch;
                gain *= FmodStudio.BusGain(step.Bus.Id);
                // a transition's fade curve is its track's: on the instruments on that track only
                if (i == 0 && fade?.fadeOwner != null && fade.fadeCurves.TryGetValue(step.Bus.Id, out var pts))
                {
                    float g = pts.At(fade.fadeOwner.Age - fade.fadeStart, 1);
                    db += g > 0 ? 20 * MathF.Log10(g) : -80;
                }
            }
        }

        void Levels(ref float gain, ref float ratio)
        {
            float db = gainDb, st = pitchSt;
            if (!IsEvent && Node.HasProps) Properties(Node, ref randoms, ref drawn, ref db, ref st);
            ChainLevels(ref db, ref st, ref gain);
            gain *= db <= -80 ? 0f : MathF.Pow(10f, db / 20f);
            ratio *= MathF.Pow(2f, st / 12f);
            if (fadeIn > 0) gain *= Math.Clamp((float)((Age - Delay) / fadeIn), 0f, 1f);
            if (Releasing && ReleaseTime > 0 && !transitionRelease) gain *= Math.Clamp(1f - (float)((Age - ReleaseAt) / ReleaseTime), 0f, 1f);
            if (Context != null) Context.Levels(ref gain, ref ratio);
            else if (Instance != null) { gain *= Instance.Volume * Instance.Gain3D; ratio *= Instance.Pitch; }
        }

        // ---- instruments ----

        FPlayer Instrument(string id, double offset = 0)
        {
            if (id == null || !Bank.Nodes.TryGetValue(id, out var d) || !Matches(d.Conditions) || FmodStudio.Random() * 100 >= d.Chance) return null;
            return new FPlayer(Instance, Bank, null, d, this, id) { Pos = offset };
        }

        void AddInstrument(string id, int box, double offset = 0)
        {
            var p = Instrument(id, offset);
            if (p == null) return;
            p.locked = locked || (IsEvent && box >= 0);
            children.Add(new Child { P = p, Box = box, Key = id });
        }

        /// <summary>Its conditions stopped holding: an envelope's release, else a loop plays out.</summary>
        void Untrigger()
        {
            double r = ReleaseLength();
            if (r > 0) { Release(r); return; }
            repeats = 0;
            untriggered = true;
            Voice?.Finish();
            foreach (var c in children) c.P.Untrigger();
        }

        public void Release(double fade)
        {
            if (Releasing) return;
            ReleaseTime = fade; ReleaseAt = Age; Releasing = true;
            if (fade <= 0) { Detach(0); Done = true; }
        }

        public double ReleaseLength() => IsEvent ? 0 : Node.ReleaseLength();

        /// <summary>Stop with fade-out (STOP_ALLOWFADEOUT): what has an envelope plays its release, the rest stops; the
        /// event triggers nothing more.</summary>
        public void StopAllowFadeout()
        {
            if (leaving) return;
            if (IsEvent && !Stopping)
                foreach (var t in Ev.Transitions)
                    if (t.OnStop && Pos + EPS >= t.At && Pos <= t.End + EPS) { leaving = true; return; }
            Stopping = true;
            for (int i = children.Count - 1; i >= 0; i--)
            {
                var c = children[i].P;
                double r = c.ReleaseLength();
                if (r > 0) c.Release(r);
                else if (c.IsEvent || c.HasChildren) c.StopAllowFadeout();
                else { c.Detach(0); c.Done = true; }
            }
        }

        void Select()
        {
            var entries = Node.Entries;
            if (entries.Length == 0) return;
            string mode = Node.Mode;
            string selector = Bank.Name + ":" + Key;
            int previous = FmodStudio.Selections.TryGetValue(selector, out var pv) ? pv : -1;
            int at = 0;
            if (mode == "PlaySequential" || mode == "GlobalSequential" || mode == "InstanceSequential") at = (previous + 1) % entries.Length;
            else
            {
                float weight = 0;
                bool exclude = mode == "SmartRandom" && entries.Length > 1;
                for (int i = 0; i < entries.Length; i++) if (!exclude || i != previous) weight += entries[i].Weight;
                float pick = FmodStudio.Random() * weight;
                for (int i = 0; i < entries.Length; i++)
                {
                    if (exclude && i == previous) continue;
                    at = i; pick -= entries[i].Weight;
                    if (pick < 0) break;
                }
            }
            FmodStudio.Selections[selector] = at;
            AddInstrument(entries[at].Guid, -1, Pos);
            Pos = 0;
        }

        double Quantized(FTransition tr)
        {
            string unit = tr.QUnit;
            if (unit == "None" || string.IsNullOrEmpty(unit)) return Pos;
            double bpm = 120, origin = 0, bar = 4;
            foreach (var t in Ev.Tempos)
                if (t.At <= Pos + EPS) { bpm = t.Bpm; origin = t.At; bar = t.Bar; }
            double beats = unit == "Bar" ? bar : unit == "HalfNote" ? 2 : unit == "EighthNote" ? 0.5 : unit == "SixteenthNote" ? 0.25 : 1;
            double interval = 60 / bpm * beats * (tr.QMultiplier > 0 ? tr.QMultiplier : 1);
            if (interval <= 0) return Pos;
            double frame = 1.0 / 60;   // the events step once a game frame here: a point within a frame counts as reached
            return origin + Math.Ceiling((Pos - origin - frame) / interval) * interval;
        }

        void EventTick()
        {
            var trans = Ev.Transitions;
            bool allowTransitions = bridge == null;
            if (bridge != null)
            {
                double elapsed = Age - bridgeStart;
                double destinationAt = bridge.Length - bridge.LeadOut;
                if (!destinationStarted && elapsed + EPS >= destinationAt)
                {
                    Pos = bridge.To; destinationStarted = true;
                    foreach (var k in boxKeys) enabled[k] = false;
                }
                if (elapsed + EPS >= bridge.Length) bridge = null;
                else if (!destinationStarted) return;
            }
            bool leadOut = !allowTransitions && bridge != null && destinationStarted;
            for (int i = 0; (allowTransitions || leadOut) && i < trans.Length; i++)
            {
                var t = trans[i];
                if (t.OnStop && !leaving) continue;
                if (leadOut && (t.Conditions.Length > 0 || t.Length > EPS)) continue;
                bool inside = Pos + EPS >= t.At && Pos <= t.End + EPS && Matches(t.Conditions);
                if (!inside) { transitions[i] = false; continue; }
                if ((transitions.TryGetValue(i, out var was) && was) || Quantized(t) > Pos + EPS) continue;
                transitions[i] = true;
                if (FmodStudio.Random() * 100 >= t.Chance) continue;
                double destination = t.To;
                if (Math.Abs(destination - Pos) < EPS) continue;
                if (FmodStudio.TraceJumps) Log.Line($"FMOD jump {i} at {Pos:0.00} s -> {destination:0.00} s ({Instance?.Def?.Path ?? Key})");
                var kept = new List<int>();
                for (int k = 0; k < children.Count;)
                {
                    var c = children[k];
                    if (c.Box >= 0 && t.Length <= EPS)
                    {
                        var b = Ev.Boxes[c.Box];
                        if (!b.Locked && destination + EPS >= boxAt[c.Box] && destination < boxEnd[c.Box] - EPS) { kept.Add(c.Box); k++; continue; }
                    }
                    if (c.Box >= 0)
                    {
                        if (t.Length > EPS)
                        {
                            var source = c.P;
                            c.Box = -3; children[k] = c;
                            if (t.SourceFades != null)
                            {
                                source.fadeCurves = t.SourceFades; source.fadeOwner = this;
                                source.fadeStart = Age; source.sourceTimeline = Pos;
                                source.transitionRelease = true;
                            }
                            source.Release(t.LeadIn); k++;
                        }
                        else if (!Ev.Boxes[c.Box].Locked && c.P.ReleaseLength() > EPS)
                        {
                            var gone = c.P;
                            c.Box = -3; children[k] = c;
                            gone.Release(gone.ReleaseLength()); k++;
                        }
                        else { c.P.Detach(0); c.P.Destroy(); children.RemoveAt(k); }
                    }
                    else k++;
                }
                if (t.Length > EPS) { bridge = t; bridgeStart = Age; destinationStarted = false; }
                else Pos = destination;
                foreach (var k in boxKeys) enabled[k] = false;
                foreach (var k in kept) enabled[boxKeys[k]] = true;
                transitions.Clear(); transitions[i] = true;
                foreach (var bb in t.Boxes)
                {
                    var p = Instrument(bb.Id);
                    if (p != null)
                    {
                        p.Delay += bb.At;
                        p.Cutoff = p.Delay + bb.Length;
                        children.Add(new Child { P = p, Box = -4, Key = p.Key });
                    }
                }
                if (bridge != null && t.Length - t.LeadOut > EPS) return;
                if (bridge != null) { Pos = destination; destinationStarted = true; }
                markerAt = 0;
                break;
            }
            var boxes = Ev.Boxes;
            for (int i = 0; i < boxes.Length; i++)
            {
                var box = boxes[i];
                bool inside = Pos + EPS >= boxAt[i] && Pos < boxEnd[i] - EPS;
                string id = boxKeys[i];
                bool met = inside && Bank.Nodes.TryGetValue(box.Id, out var bn) && Matches(bn.Conditions);
                enabled.TryGetValue(id, out var on);
                if (inside && !met && on)
                    foreach (var c in children) if (c.Box == i) c.P.Untrigger();
                if (met && !on)
                {
                    int before = children.Count;
                    AddInstrument(box.Id, i, box.Locked ? Pos - boxAt[i] : 0);
                    if (bridge != null && children.Count > before)
                    {
                        var destination = children[children.Count - 1].P;
                        if (bridge.DestinationFades != null)
                        {
                            destination.fadeCurves = bridge.DestinationFades;
                            destination.fadeOwner = this; destination.fadeStart = bridgeStart;
                        }
                        else destination.fadeIn = bridge.LeadOut;
                    }
                }
                enabled[id] = met;
            }
            foreach (var id in Ev.ParameterInstruments)
            {
                if (!Bank.Nodes.TryGetValue(id, out var n)) continue;
                bool match = Matches(n.Conditions);
                enabled.TryGetValue(id, out var on);
                if (match && !on) AddInstrument(id, -2);
                if (!match && on)
                    foreach (var c in children) if (c.Box == -2 && c.Key == id) c.P.Release(c.P.ReleaseLength());
                enabled[id] = match;
            }
            if (First)
            {
                foreach (var id in Ev.Triggered) if (!enabled.ContainsKey(id)) AddInstrument(id, -1);
                First = false;
            }
            // timeline markers the playhead passed (EVENT_CALLBACK_TYPE.TIMELINE_MARKER), for the root event
            if (Context == null && Instance != null && Ev.Markers.Length > 0)
            {
                while (markerAt < Ev.Markers.Length && Ev.Markers[markerAt].At <= Pos + EPS)
                {
                    Instance.MarkerPassed(Ev.Markers[markerAt].Name, Ev.Markers[markerAt].At);
                    markerAt++;
                }
            }
        }

        public void Tick(int depth = 0)
        {
            if (Done || depth > 24) { Done = true; return; }
            if (Cutoff >= 0 && Age + EPS >= Cutoff) Release(ReleaseLength());
            if (Releasing && Age >= ReleaseAt + ReleaseTime - EPS) { Detach(0); Done = true; return; }
            if (Age + EPS < Delay) return;
            if (IsEvent) { if (!Stopping) EventTick(); }
            else if (!Started)
            {
                Started = true;
                switch (Node.Kind)
                {
                    case NodeKind.Waveform:
                        {
                            var s = Node.Sample;
                            float gain = 1, ratio = 1; Levels(ref gain, ref ratio);
                            double offset = Node.Offset + Node.Seek + Pos;
                            long frame = (long)(offset * s.Rate + s.Frames * Node.SeekPercent / 100);
                            Voice = FVoice.Play(s, gain, ratio, repeats, frame, Instance?.Priority ?? 128);
                            if (Voice == null) { FmodStudio.Errors++; Done = true; }
                            else { FmodStudio.VoicesStarted++; Voice.Pan = Instance?.Pan ?? 0f; }
                            break;
                        }
                    case NodeKind.Multi: Select(); break;
                    case NodeKind.Event:
                        {
                            var e = FmodStudio.EventById(Node.EventId, Bank);
                            if (e != null)
                            {
                                var p = new FPlayer(Instance, e.Bank, e, null, this, Node.EventId) { locked = locked };
                                foreach (var kv in Node.Params) p.values[kv.Key] = kv.Value;
                                children.Add(new Child { P = p, Box = -1, Key = Node.EventId });
                            }
                            else { FmodStudio.Errors++; Done = true; }
                            break;
                        }
                    case NodeKind.Command:
                        if (Node.Command == 2 && Context != null) Context.SetParameter(Node.Target, Node.Value);
                        Done = true;
                        break;
                }
            }
            if (!IsEvent && Node.Kind == NodeKind.Scatterer && !untriggered && !Stopping && Age + EPS >= NextSpawn + Delay)
            {
                int limit = Node.Count;
                if ((limit < 0 || spawnCount < limit) && children.Count < Math.Max(1, Node.Polyphony)) { Select(); spawnCount++; }
                NextSpawn = Age - Delay + FmodStudio.Range(Node.SpawnMin, Node.SpawnMax);
            }
            for (int i = 0; i < children.Count;)
            {
                var c = children[i];
                if (IsEvent && c.Box >= 0)
                {
                    // past its box's end: a sync instrument or a cut one stops, an async one with an envelope plays
                    // out its release, else to its end
                    if (Pos + EPS >= boxEnd[c.Box] && (Ev.Boxes[c.Box].Locked || (c.P.Node != null && (c.P.Node.Flags & 1) != 0) || c.P.ReleaseLength() > EPS))
                        c.P.Release(c.P.ReleaseLength());
                }
                c.P.Tick(depth + 1);
                if (c.P.Done) { c.P.Destroy(); children.RemoveAt(i); }
                else i++;
            }
            if (Voice != null && !Voice.Playing) { Voice = null; Done = true; }
            if (!IsEvent && Started && Voice == null && children.Count == 0)
            {
                // (stopped, a looping playlist inside another picked its next sound for ever: the hold button's, run 18)
                if (Node.Kind == NodeKind.Multi && repeats != 0 && !Releasing && !Stopping)
                {
                    if (repeats > 0) repeats--;
                    Select();
                    if (children.Count > 0) children[children.Count - 1].P.Tick(depth + 1);
                }
                else if (Node.Kind == NodeKind.Scatterer)
                {
                    if (untriggered || Stopping || (Node.Count > 0 && spawnCount >= Node.Count)) Done = true;
                }
                else if (Node.Kind == NodeKind.Silence) Done = Age >= Delay + Node.Duration;
                else Done = true;
            }
            if (IsEvent && Stopping && children.Count == 0) Done = true;
            if (IsEvent && bridge == null && !First && children.Count == 0 && Pos + EPS >= Ev.End) Done = true;
        }

        public void Advance(double seconds)
        {
            Age += seconds;
            if (targets.Count > 0)
            {
                List<string> reached = null;
                foreach (var kv in targets)
                {
                    float speed = Bank.Params.TryGetValue(kv.Key, out var p) ? p.SeekSpeed : 0;
                    values.TryGetValue(kv.Key, out var value);
                    if (kv.Value < value && p != null && p.SeekSpeedDown > 0) speed = p.SeekSpeedDown;
                    float step = (float)seconds * speed;
                    value = speed <= 0 ? kv.Value : value < kv.Value ? Math.Min(value + step, kv.Value) : Math.Max(value - step, kv.Value);
                    values[kv.Key] = value;
                    if (value == kv.Value && Context == null) (reached ??= new List<string>()).Add(kv.Key);
                }
                if (reached != null) foreach (var k in reached) targets.Remove(k);
            }
            if (IsEvent && !Releasing && !Stopping && (bridge == null || destinationStarted)) Pos += seconds;
            foreach (var c in children) c.P.Advance(seconds);
        }

        public void ApplyLevels()
        {
            if (Voice != null)
            {
                float gain = 1, ratio = 1; Levels(ref gain, ref ratio);
                Voice.Levels(gain, ratio, Instance?.Pan ?? 0f);
            }
            foreach (var c in children) c.P.ApplyLevels();
        }

        public void PauseVoices(bool paused)
        {
            if (Voice != null) Audio.Pause(Voice.Src, paused);
            foreach (var c in children) c.P.PauseVoices(paused);
        }

        public double Boundary()
        {
            double next = TICK;
            if (Delay > Age + EPS) next = Math.Min(next, Delay - Age);
            if (Releasing && ReleaseAt + ReleaseTime > Age + EPS) next = Math.Min(next, ReleaseAt + ReleaseTime - Age);
            if (Cutoff > Age + EPS) next = Math.Min(next, Cutoff - Age);
            if (!IsEvent && Node.Kind == NodeKind.Scatterer && NextSpawn + Delay > Age + EPS) next = Math.Min(next, NextSpawn + Delay - Age);
            if (IsEvent && !Stopping)
            {
                if (bridge != null)
                {
                    double end = bridgeStart + bridge.Length;
                    double destination = end - bridge.LeadOut;
                    if (end > Age + EPS) next = Math.Min(next, end - Age);
                    if (destination > Age + EPS) next = Math.Min(next, destination - Age);
                }
                for (int i = 0; i < boxAt.Length; i++)
                {
                    if (boxAt[i] > Pos + EPS) next = Math.Min(next, boxAt[i] - Pos);
                    if (boxEnd[i] > Pos + EPS) next = Math.Min(next, boxEnd[i] - Pos);
                }
                var tr = Ev.Transitions;
                for (int i = 0; i < tr.Length; i++)
                {
                    if (tr[i].OnStop && !leaving) continue;
                    if (tr[i].At > Pos + EPS) next = Math.Min(next, tr[i].At - Pos);
                    else if (Pos <= tr[i].End + EPS && Matches(tr[i].Conditions))
                    {
                        double q = Quantized(tr[i]); if (q > Pos + EPS) next = Math.Min(next, q - Pos);
                    }
                }
            }
            foreach (var c in children) next = Math.Min(next, c.P.Boundary());
            return next;
        }

        /// <summary>Moves the playhead (setTimelinePosition): the boxes are entered again from there.</summary>
        public void Seek(double seconds)
        {
            for (int k = children.Count - 1; k >= 0; k--)
                if (children[k].Box >= 0) { children[k].P.Detach(0); children[k].P.Destroy(); children.RemoveAt(k); }
            foreach (var k in boxKeys) enabled[k] = false;
            transitions.Clear();
            Pos = Math.Max(0, seconds);
            markerAt = 0;
            while (markerAt < Ev.Markers.Length && Ev.Markers[markerAt].At < Pos - EPS) markerAt++;
        }

        public int CountVoices()
        {
            int n = Voice != null ? 1 : 0;
            foreach (var c in children) n += c.P.CountVoices();
            return n;
        }
    }
}
