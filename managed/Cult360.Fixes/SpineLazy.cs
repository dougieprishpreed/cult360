using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using Spine;

namespace Cult360.Fixes
{
    /// <summary>
    /// Spine 3.8 binary skeletons read on demand (SkeletonBinary.ReadSkeletonData). The game reads a skeleton whole: the
    /// follower's 8 MB binary holds 624 skins and 1,036 animations, ~66 MB of attachments and timelines in the PC's heap,
    /// and the game loads it twice (a copy in resources.assets and one in an Addressables bundle): the first gameplay
    /// scene held 442 MB in all, the console has ~260 MB. A follower shows a few skins and plays a few animations.
    ///
    /// Here the header, bones, slots, constraints, the default skin and the events are read as the game reads them; each
    /// other skin's name, bones and constraints too, its attachments stepped over (their place kept); each animation's
    /// name and duration, its timelines stepped over. A skin's attachments are read when its attachment map is first
    /// read (Skin.attachments), an animation's timelines when they are (Animation.timelines / timelineIds): the patcher
    /// turns every read of those fields in the game's assemblies into SkinAttachments / AnimationTimelines /
    /// AnimationTimelineIds, which read the part with the game's own ReadAttachment / ReadAnimation. The skeleton's bytes
    /// are not kept: a TextAsset's bytes come from a CHOB file (Unity360.Engine.Blobs says where), and a part's bytes are
    /// read from there when it is first used; only bytes of unknown origin are kept (shared by identical skeletons). The
    /// string table is shared by identical skeletons (the follower's two copies).
    ///
    /// A skeleton of 1 MB or more is not read into an array at all (the console's ninth run: SkeletonDataAsset asked for
    /// Follower.skel's 20 MB with 14 MB free, twenty times, and the first gameplay scene ended in an OutOfMemoryException):
    /// its bytes stay in the data file (the CHIX hole, tools/console_trims.py), and GetSkeletonData's two steps that take
    /// them (TextAsset.bytes, ReadSkeletonData(byte[])) hand this reader a FileBytes window over the file instead.
    ///
    /// U360_SPINE_VERIFY=1 (the PC's JIT player): every skeleton is also read by the game's original reader, all its
    /// parts are read here, and the two are compared field by field ("SPINE verify" lines).
    /// </summary>
    public static class SpineLazy
    {
        sealed class Source
        {
            public byte[] Bytes;               // null when read from the data file (Path, Offset)
            public string Path;
            public long Offset;
            public ExposedList<string> Strings;
            public SkeletonBinary Binary;      // the attachment loader and scale the skeleton was read with
            public SkeletonData Data;
            public bool Nonessential;
        }

        sealed class Part
        {
            public Source Src;
            public int At;      // a skin: its first slot's index; an animation: its first timeline count
            public int End;     // the byte after the part
            public int Count;   // a skin: the slots with attachments
        }

        static readonly ConditionalWeakTable<Skin, Part> skins = new ConditionalWeakTable<Skin, Part>();
        static readonly ConditionalWeakTable<Animation, Part> animations = new ConditionalWeakTable<Animation, Part>();
        static readonly Dictionary<(int, ulong), WeakReference<byte[]>> shared = new Dictionary<(int, ulong), WeakReference<byte[]>>();
        static readonly Dictionary<(string, int), WeakReference<ExposedList<string>>> sharedStrings =
            new Dictionary<(string, int), WeakReference<ExposedList<string>>>();
        static readonly bool verify = Environment.GetEnvironmentVariable("U360_SPINE_VERIFY") == "1";

        /// <summary>Counts for the log: parts made on demand.</summary>
        public static int SkinsRead, AnimationsRead, SkinsDeferred, AnimationsDeferred, FromFile, Kept, StringsShared;

        [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_buffer")]
        static extern ref byte[] StreamBuffer(MemoryStream s);

        [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_origin")]
        static extern ref int StreamOrigin(MemoryStream s);

        [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_length")]
        static extern ref int StreamLength(MemoryStream s);

        /// <summary>The stream's bytes: a MemoryStream's own array when it is the whole of it (SkeletonDataAsset reads a
        /// TextAsset's bytes through one), else a copy.</summary>
        static byte[] BytesOf(Stream file)
        {
            if (file is MemoryStream ms && file.Position == 0)
            {
                var buf = StreamBuffer(ms);
                if (buf != null && StreamOrigin(ms) == 0 && StreamLength(ms) == buf.Length) return buf;
            }
            var copy = new MemoryStream();
            file.CopyTo(copy);
            return copy.ToArray();
        }

        static byte[] Share(byte[] b)
        {
            ulong h = 14695981039346656037;
            for (int i = 0; i < b.Length; i++) h = (h ^ b[i]) * 1099511628211;
            var key = (b.Length, h);
            if (shared.TryGetValue(key, out var w) && w.TryGetTarget(out var have) && have.AsSpan().SequenceEqual(b)) return have;
            shared[key] = new WeakReference<byte[]>(b);
            return b;
        }

        static SkeletonBinary.SkeletonInput InputAt(Part part)
        {
            var src = part.Src;
            MemoryStream ms;
            if (src.Bytes != null) ms = new MemoryStream(src.Bytes, part.At, src.Bytes.Length - part.At, false);
            else
            {
                var b = new byte[part.End - part.At];
                Unity360.Engine.Blobs.ReadAt(src.Path, src.Offset + part.At, b, 0, b.Length);
                ms = new MemoryStream(b, false);
            }
            var input = new SkeletonBinary.SkeletonInput(ms);
            input.strings = src.Strings;
            return input;
        }

        /// <summary>
        /// A TextAsset's bytes left in their file, read forward through a window: the reader's SkeletonInput reads them as
        /// a stream (ReadByte, Read, Position), the Scan steps over the same bytes by index (At), both through the one
        /// window. The skeleton keeps only the file and offset (Source.Path, Source.Offset).
        /// </summary>
        sealed class FileBytes : Stream
        {
            public const int WindowBytes = 128 << 10;
            public readonly string Path;
            public readonly long Offset;
            public readonly int Count;
            readonly byte[] win = new byte[WindowBytes];
            int winAt, winLen, pos;

            public FileBytes(string path, long offset, int count) { Path = path; Offset = offset; Count = count; }

            void Fill(int at)
            {
                winAt = at;
                winLen = Math.Min(win.Length, Count - at);
                if (winLen > 0) Unity360.Engine.Blobs.ReadAt(Path, Offset + at, win, 0, winLen);
                else winLen = 0;
            }

            /// <summary>The byte at i of the value (the window moved there when it lies outside).</summary>
            public byte At(int i)
            {
                if ((uint)(i - winAt) >= (uint)winLen)
                {
                    if ((uint)i >= (uint)Count) throw new EndOfStreamException();
                    Fill(i);
                }
                return win[i - winAt];
            }

            public byte[] ReadAll()
            {
                var all = new byte[Count];
                Unity360.Engine.Blobs.ReadAt(Path, Offset, all, 0, Count);
                return all;
            }

            public override int ReadByte()
            {
                if (pos >= Count) return -1;
                if ((uint)(pos - winAt) >= (uint)winLen) Fill(pos);
                return win[pos++ - winAt];
            }

            public override int Read(byte[] buffer, int offset, int count)
            {
                int done = 0;
                while (count > 0 && pos < Count)
                {
                    if ((uint)(pos - winAt) >= (uint)winLen) Fill(pos);
                    int n = Math.Min(count, winAt + winLen - pos);
                    Buffer.BlockCopy(win, pos - winAt, buffer, offset, n);
                    pos += n; offset += n; count -= n; done += n;
                }
                return done;
            }

            public override bool CanRead => true;
            public override bool CanSeek => true;
            public override bool CanWrite => false;
            public override long Length => Count;
            public override long Position { get => pos; set => pos = checked((int)value); }
            public override long Seek(long offset, SeekOrigin origin)
            {
                Position = origin == SeekOrigin.Begin ? offset : origin == SeekOrigin.Current ? pos + offset : Count + offset;
                return pos;
            }
            public override void Flush() { }
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }

        // GetSkeletonData's TextAsset.bytes for a skeleton left in its file: a token (an empty array of its own) that the
        // next step, ReadSkeletonData(byte[]), finds here
        static readonly ConditionalWeakTable<byte[], FileBytes> inFile = new ConditionalWeakTable<byte[], FileBytes>();

        /// <summary>SkeletonDataAsset.GetSkeletonData's skeletonJSON.bytes: a skeleton left in its file (1 MB or more)
        /// is not read here; the TextAsset's own bytes otherwise.</summary>
        [IlEdit("Spine.Unity.SkeletonDataAsset", "GetSkeletonData", "callvirt *TextAsset::get_bytes")]
        public static byte[] SkeletonAssetBytes(UnityEngine.TextAsset text)
        {
            if (Unity360.Engine.Blobs.LocateText(text, out string path, out long offset, out int count))
            {
                var token = new byte[0];
                inFile.AddOrUpdate(token, new FileBytes(path, offset, count));
                return token;
            }
            return text.bytes;
        }

        /// <summary>SkeletonDataAsset.ReadSkeletonData(byte[], AttachmentLoader, float), as the game's (a SkeletonBinary
        /// with the loader and scale reads a stream of the bytes), or from the file for SkeletonAssetBytes' token.</summary>
        [IlEdit("Spine.Unity.SkeletonDataAsset", "GetSkeletonData", "call *SkeletonDataAsset::ReadSkeletonData(System.Byte[]")]
        public static SkeletonData ReadSkeletonAsset(byte[] bytes, AttachmentLoader attachmentLoader, float scale)
        {
            var binary = new SkeletonBinary(attachmentLoader) { Scale = scale };
            if (bytes != null && inFile.TryGetValue(bytes, out var file))
            {
                inFile.Remove(bytes);
                return ReadSkeletonData(binary, file);
            }
            using (var ms = new MemoryStream(bytes))
                return binary.ReadSkeletonData(ms);
        }

        [Replaces("Spine.SkeletonBinary", "ReadSkeletonData", KeepOriginal = true)]
        public static SkeletonData ReadSkeletonData(SkeletonBinary self, Stream file)
        {
            if (file == null) throw new ArgumentNullException("file");
            byte[] bytes = null;
            bool located;
            string blobPath;
            long blobOffset;
            Stream stream;
            var fileBytes = file as FileBytes;
            if (fileBytes != null)
            {
                located = true;
                blobPath = fileBytes.Path;
                blobOffset = fileBytes.Offset;
                fileBytes.Position = 0;
                stream = fileBytes;
            }
            else
            {
                bytes = BytesOf(file);
                located = Unity360.Engine.Blobs.Locate(bytes, out blobPath, out blobOffset);
                stream = new MemoryStream(bytes, false);
            }
            int total = bytes != null ? bytes.Length : fileBytes.Count;
            var skeletonInput = new SkeletonBinary.SkeletonInput(stream);
            float scale = self.Scale;
            SkeletonData skeletonData = new SkeletonData();
            // ---- as SkeletonBinary.ReadSkeletonData: the header, bones, slots and constraints
            skeletonData.hash = skeletonInput.ReadString();
            if (skeletonData.hash.Length == 0) skeletonData.hash = null;
            skeletonData.version = skeletonInput.ReadString();
            if (skeletonData.version.Length == 0) skeletonData.version = null;
            if ("3.8.75" == skeletonData.version) throw new Exception("Unsupported skeleton data, please export with a newer version of Spine.");
            skeletonData.x = skeletonInput.ReadFloat();
            skeletonData.y = skeletonInput.ReadFloat();
            skeletonData.width = skeletonInput.ReadFloat();
            skeletonData.height = skeletonInput.ReadFloat();
            bool nonessential = skeletonInput.ReadBoolean();
            if (nonessential)
            {
                skeletonData.fps = skeletonInput.ReadFloat();
                skeletonData.imagesPath = skeletonInput.ReadString();
                if (string.IsNullOrEmpty(skeletonData.imagesPath)) skeletonData.imagesPath = null;
                skeletonData.audioPath = skeletonInput.ReadString();
                if (string.IsNullOrEmpty(skeletonData.audioPath)) skeletonData.audioPath = null;
            }
            int num;
            skeletonInput.strings = new ExposedList<string>(num = skeletonInput.ReadInt(optimizePositive: true));
            object[] array = skeletonInput.strings.Resize(num).Items;
            for (int i = 0; i < num; i++) array[i] = skeletonInput.ReadString();
            if (skeletonData.hash != null)
            {
                var key = (skeletonData.hash, total);
                if (sharedStrings.TryGetValue(key, out var ws) && ws.TryGetTarget(out var have) && have.Count == num)
                {
                    skeletonInput.strings = have;
                    StringsShared++;
                }
                else sharedStrings[key] = new WeakReference<ExposedList<string>>(skeletonInput.strings);
            }
            array = skeletonData.bones.Resize(num = skeletonInput.ReadInt(optimizePositive: true)).Items;
            for (int j = 0; j < num; j++)
            {
                string name = skeletonInput.ReadString();
                BoneData parent = j == 0 ? null : skeletonData.bones.Items[skeletonInput.ReadInt(optimizePositive: true)];
                BoneData boneData = new BoneData(j, name, parent);
                boneData.rotation = skeletonInput.ReadFloat();
                boneData.x = skeletonInput.ReadFloat() * scale;
                boneData.y = skeletonInput.ReadFloat() * scale;
                boneData.scaleX = skeletonInput.ReadFloat();
                boneData.scaleY = skeletonInput.ReadFloat();
                boneData.shearX = skeletonInput.ReadFloat();
                boneData.shearY = skeletonInput.ReadFloat();
                boneData.length = skeletonInput.ReadFloat() * scale;
                boneData.transformMode = SkeletonBinary.TransformModeValues[skeletonInput.ReadInt(optimizePositive: true)];
                boneData.skinRequired = skeletonInput.ReadBoolean();
                if (nonessential) skeletonInput.ReadInt();
                array[j] = boneData;
            }
            array = skeletonData.slots.Resize(num = skeletonInput.ReadInt(optimizePositive: true)).Items;
            for (int k = 0; k < num; k++)
            {
                string name2 = skeletonInput.ReadString();
                BoneData boneData2 = skeletonData.bones.Items[skeletonInput.ReadInt(optimizePositive: true)];
                SlotData slotData = new SlotData(k, name2, boneData2);
                int c = skeletonInput.ReadInt();
                slotData.r = (float)(((uint)c & 0xFF000000u) >> 24) / 255f;
                slotData.g = (float)((c & 0xFF0000) >> 16) / 255f;
                slotData.b = (float)((c & 0xFF00) >> 8) / 255f;
                slotData.a = (float)(c & 0xFF) / 255f;
                int c2 = skeletonInput.ReadInt();
                if (c2 != -1)
                {
                    slotData.hasSecondColor = true;
                    slotData.r2 = (float)((c2 & 0xFF0000) >> 16) / 255f;
                    slotData.g2 = (float)((c2 & 0xFF00) >> 8) / 255f;
                    slotData.b2 = (float)(c2 & 0xFF) / 255f;
                }
                slotData.attachmentName = skeletonInput.ReadStringRef();
                slotData.blendMode = (BlendMode)skeletonInput.ReadInt(optimizePositive: true);
                array[k] = slotData;
            }
            array = skeletonData.ikConstraints.Resize(num = skeletonInput.ReadInt(optimizePositive: true)).Items;
            for (int l = 0; l < num; l++)
            {
                IkConstraintData ik = new IkConstraintData(skeletonInput.ReadString());
                ik.order = skeletonInput.ReadInt(optimizePositive: true);
                ik.skinRequired = skeletonInput.ReadBoolean();
                int nb;
                object[] bones = ik.bones.Resize(nb = skeletonInput.ReadInt(optimizePositive: true)).Items;
                for (int m = 0; m < nb; m++) bones[m] = skeletonData.bones.Items[skeletonInput.ReadInt(optimizePositive: true)];
                ik.target = skeletonData.bones.Items[skeletonInput.ReadInt(optimizePositive: true)];
                ik.mix = skeletonInput.ReadFloat();
                ik.softness = skeletonInput.ReadFloat() * scale;
                ik.bendDirection = skeletonInput.ReadSByte();
                ik.compress = skeletonInput.ReadBoolean();
                ik.stretch = skeletonInput.ReadBoolean();
                ik.uniform = skeletonInput.ReadBoolean();
                array[l] = ik;
            }
            array = skeletonData.transformConstraints.Resize(num = skeletonInput.ReadInt(optimizePositive: true)).Items;
            for (int n = 0; n < num; n++)
            {
                TransformConstraintData tc = new TransformConstraintData(skeletonInput.ReadString());
                tc.order = skeletonInput.ReadInt(optimizePositive: true);
                tc.skinRequired = skeletonInput.ReadBoolean();
                int nb;
                object[] bones = tc.bones.Resize(nb = skeletonInput.ReadInt(optimizePositive: true)).Items;
                for (int m = 0; m < nb; m++) bones[m] = skeletonData.bones.Items[skeletonInput.ReadInt(optimizePositive: true)];
                tc.target = skeletonData.bones.Items[skeletonInput.ReadInt(optimizePositive: true)];
                tc.local = skeletonInput.ReadBoolean();
                tc.relative = skeletonInput.ReadBoolean();
                tc.offsetRotation = skeletonInput.ReadFloat();
                tc.offsetX = skeletonInput.ReadFloat() * scale;
                tc.offsetY = skeletonInput.ReadFloat() * scale;
                tc.offsetScaleX = skeletonInput.ReadFloat();
                tc.offsetScaleY = skeletonInput.ReadFloat();
                tc.offsetShearY = skeletonInput.ReadFloat();
                tc.rotateMix = skeletonInput.ReadFloat();
                tc.translateMix = skeletonInput.ReadFloat();
                tc.scaleMix = skeletonInput.ReadFloat();
                tc.shearMix = skeletonInput.ReadFloat();
                array[n] = tc;
            }
            array = skeletonData.pathConstraints.Resize(num = skeletonInput.ReadInt(optimizePositive: true)).Items;
            for (int p = 0; p < num; p++)
            {
                PathConstraintData pc = new PathConstraintData(skeletonInput.ReadString());
                pc.order = skeletonInput.ReadInt(optimizePositive: true);
                pc.skinRequired = skeletonInput.ReadBoolean();
                int nb;
                object[] bones = pc.bones.Resize(nb = skeletonInput.ReadInt(optimizePositive: true)).Items;
                for (int m = 0; m < nb; m++) bones[m] = skeletonData.bones.Items[skeletonInput.ReadInt(optimizePositive: true)];
                pc.target = skeletonData.slots.Items[skeletonInput.ReadInt(optimizePositive: true)];
                // (the game maps these through Enum.GetValues: the enums' values are 0, 1, 2 in order)
                pc.positionMode = (PositionMode)skeletonInput.ReadInt(optimizePositive: true);
                pc.spacingMode = (SpacingMode)skeletonInput.ReadInt(optimizePositive: true);
                pc.rotateMode = (RotateMode)skeletonInput.ReadInt(optimizePositive: true);
                pc.offsetRotation = skeletonInput.ReadFloat();
                pc.position = skeletonInput.ReadFloat();
                if (pc.positionMode == PositionMode.Fixed) pc.position *= scale;
                pc.spacing = skeletonInput.ReadFloat();
                if (pc.spacingMode == SpacingMode.Length || pc.spacingMode == SpacingMode.Fixed) pc.spacing *= scale;
                pc.rotateMix = skeletonInput.ReadFloat();
                pc.translateMix = skeletonInput.ReadFloat();
                array[p] = pc;
            }
            var src = new Source { Strings = skeletonInput.strings, Binary = self, Data = skeletonData, Nonessential = nonessential };
            if (located) { src.Path = blobPath; src.Offset = blobOffset; FromFile++; }
            else { src.Bytes = Share(bytes); Kept++; }
            // ---- the default skin whole (the game's ReadSkin); the others' names, bones and constraints
            Skin skin = self.ReadSkin(skeletonInput, skeletonData, defaultSkin: true, nonessential);
            if (skin != null)
            {
                skeletonData.defaultSkin = skin;
                skeletonData.skins.Add(skin);
            }
            int first = skeletonData.skins.Count;
            array = skeletonData.skins.Resize(num = first + skeletonInput.ReadInt(optimizePositive: true)).Items;
            var scan = fileBytes != null ? new Scan(fileBytes, nonessential) : new Scan(bytes, nonessential);
            for (int s = first; s < num; s++)
            {
                var named = new Skin(skeletonInput.ReadStringRef());
                int nb = skeletonInput.ReadInt(optimizePositive: true);
                for (int m = 0; m < nb; m++) named.bones.Add(skeletonData.bones.Items[skeletonInput.ReadInt(optimizePositive: true)]);
                for (int m = 0, c = skeletonInput.ReadInt(optimizePositive: true); m < c; m++)
                    named.constraints.Add(skeletonData.ikConstraints.Items[skeletonInput.ReadInt(optimizePositive: true)]);
                for (int m = 0, c = skeletonInput.ReadInt(optimizePositive: true); m < c; m++)
                    named.constraints.Add(skeletonData.transformConstraints.Items[skeletonInput.ReadInt(optimizePositive: true)]);
                for (int m = 0, c = skeletonInput.ReadInt(optimizePositive: true); m < c; m++)
                    named.constraints.Add(skeletonData.pathConstraints.Items[skeletonInput.ReadInt(optimizePositive: true)]);
                named.constraints.TrimExcess();
                int slots = skeletonInput.ReadInt(optimizePositive: true);
                var part = new Part { Src = src, At = (int)stream.Position, Count = slots };
                scan.Pos = part.At;
                scan.SkinAttachments(slots);
                part.End = scan.Pos;
                stream.Position = scan.Pos;
                named.attachments = null;
                skins.Add(named, part);
                SkinsDeferred++;
                array[s] = named;
            }
            // the default skin's linked meshes (the others' come with their skins)
            ResolveLinked(src);
            // ---- events, as the game reads them
            array = skeletonData.events.Resize(num = skeletonInput.ReadInt(optimizePositive: true)).Items;
            for (int e = 0; e < num; e++)
            {
                EventData eventData = new EventData(skeletonInput.ReadStringRef());
                eventData.Int = skeletonInput.ReadInt(optimizePositive: false);
                eventData.Float = skeletonInput.ReadFloat();
                eventData.String = skeletonInput.ReadString();
                eventData.AudioPath = skeletonInput.ReadString();
                if (eventData.AudioPath != null)
                {
                    eventData.Volume = skeletonInput.ReadFloat();
                    eventData.Balance = skeletonInput.ReadFloat();
                }
                array[e] = eventData;
            }
            // ---- animations: names and durations
            array = skeletonData.animations.Resize(num = skeletonInput.ReadInt(optimizePositive: true)).Items;
            for (int a = 0; a < num; a++)
            {
                string name = skeletonInput.ReadString();
                var part = new Part { Src = src, At = (int)stream.Position };
                scan.Pos = part.At;
                float duration = scan.Animation(skeletonData);
                part.End = scan.Pos;
                stream.Position = scan.Pos;
                var anim = new Animation(name, new ExposedList<Timeline>(0), duration);
                anim.timelines = null;
                anim.timelineIds = null;
                animations.Add(anim, part);
                AnimationsDeferred++;
                array[a] = anim;
            }
            if (verify) Verify(self, bytes ?? fileBytes.ReadAll(), skeletonData);
            return skeletonData;
        }

        // ---- the parts read when first used

        [ReadsField("Spine.Skin", "attachments")]
        public static Dictionary<Skin.SkinKey, Skin.SkinEntry> SkinAttachments(Skin skin) => skin.attachments ?? ReadSkin(skin);

        [ReadsField("Spine.Animation", "timelines")]
        public static ExposedList<Timeline> AnimationTimelines(Animation animation) => animation.timelines ?? ReadAnimation(animation).timelines;

        [ReadsField("Spine.Animation", "timelineIds")]
        public static HashSet<int> AnimationTimelineIds(Animation animation) => animation.timelineIds ?? ReadAnimation(animation).timelineIds;

        static Dictionary<Skin.SkinKey, Skin.SkinEntry> ReadSkin(Skin skin)
        {
            skin.attachments = new Dictionary<Skin.SkinKey, Skin.SkinEntry>(Skin.SkinKeyComparer.Instance);
            if (!skins.TryGetValue(skin, out var part)) return skin.attachments;
            skins.Remove(skin);
            var src = part.Src;
            var input = InputAt(part);
            // as SkeletonBinary.ReadSkin's attachment loop
            for (int m = 0; m < part.Count; m++)
            {
                int slotIndex = input.ReadInt(optimizePositive: true);
                for (int n = 0, c = input.ReadInt(optimizePositive: true); n < c; n++)
                {
                    string name = input.ReadStringRef();
                    Attachment attachment = src.Binary.ReadAttachment(input, src.Data, skin, slotIndex, name, src.Nonessential);
                    if (attachment != null) skin.SetAttachment(slotIndex, name, attachment);
                }
            }
            SkinsRead++;
            ResolveLinked(src);
            return skin.attachments;
        }

        static Animation ReadAnimation(Animation animation)
        {
            if (!animations.TryGetValue(animation, out var part))
            {
                animation.timelines ??= new ExposedList<Timeline>(0);
                animation.timelineIds ??= new HashSet<int>();
                return animation;
            }
            animations.Remove(animation);
            var read = part.Src.Binary.ReadAnimation(animation.name, InputAt(part), part.Src.Data);
            animation.timelines = read.timelines;
            animation.timelineIds = read.timelineIds;
            AnimationsRead++;
            return animation;
        }

        /// <summary>As the end of SkeletonBinary.ReadSkeletonData: the linked meshes read so far get their parents (a
        /// parent in a skin not read yet is read now, which may add more).</summary>
        static void ResolveLinked(Source src)
        {
            var list = src.Binary.linkedMeshes;
            while (list.Count > 0)
            {
                var linkedMesh = list[list.Count - 1];
                list.RemoveAt(list.Count - 1);
                Skin from = linkedMesh.skin == null ? src.Data.DefaultSkin : src.Data.FindSkin(linkedMesh.skin);
                if (from == null) throw new Exception("Skin not found: " + linkedMesh.skin);
                Attachment attachment = from.GetAttachment(linkedMesh.slotIndex, linkedMesh.parent);
                if (attachment == null) throw new Exception("Parent mesh not found: " + linkedMesh.parent);
                linkedMesh.mesh.DeformAttachment = linkedMesh.inheritDeform ? (VertexAttachment)attachment : linkedMesh.mesh;
                linkedMesh.mesh.ParentMesh = (MeshAttachment)attachment;
                linkedMesh.mesh.UpdateUVs();
            }
        }

        /// <summary>Steps over a skin's attachments and an animation's timelines as the game's reader reads them.</summary>
        sealed class Scan
        {
            readonly byte[] b;          // the bytes in memory, or null: read through f's window
            readonly FileBytes f;
            readonly bool nonessential;
            public int Pos;

            public Scan(byte[] bytes, bool nonessential) { b = bytes; this.nonessential = nonessential; }
            public Scan(FileBytes file, bool nonessential) { f = file; this.nonessential = nonessential; }

            int At(int i) => b != null ? b[i] : f.At(i);

            int Byte() => At(Pos++);

            int VarInt()
            {
                int v = At(Pos++), r = v & 0x7F;
                if ((v & 0x80) != 0)
                {
                    v = At(Pos++); r |= (v & 0x7F) << 7;
                    if ((v & 0x80) != 0)
                    {
                        v = At(Pos++); r |= (v & 0x7F) << 14;
                        if ((v & 0x80) != 0)
                        {
                            v = At(Pos++); r |= (v & 0x7F) << 21;
                            if ((v & 0x80) != 0) r |= (At(Pos++) & 0x7F) << 28;
                        }
                    }
                }
                return r;
            }

            float Float()
            {
                int i = At(Pos) << 24 | At(Pos + 1) << 16 | At(Pos + 2) << 8 | At(Pos + 3);
                Pos += 4;
                return BitConverter.Int32BitsToSingle(i);
            }

            void Skip(int n) => Pos += n;

            void String() { int n = VarInt(); if (n > 1) Pos += n - 1; }

            void Vertices(int count)
            {
                if (Byte() == 0) { Skip(count * 8); return; }
                for (int i = 0; i < count; i++)
                {
                    int bones = VarInt();
                    for (int j = 0; j < bones; j++) { VarInt(); Skip(12); }
                }
            }

            void Shorts() => Skip(VarInt() * 2);

            void Curve() { if (Byte() == 2) Skip(16); }

            public void SkinAttachments(int slots)
            {
                for (int m = 0; m < slots; m++)
                {
                    VarInt();                                   // slot
                    for (int n = 0, c = VarInt(); n < c; n++)
                    {
                        VarInt();                               // the attachment's key
                        Attachment();
                    }
                }
            }

            void Attachment()
            {
                VarInt();                                       // its name
                switch ((AttachmentType)Byte())
                {
                    case AttachmentType.Region:
                        VarInt(); Skip(7 * 4 + 4);              // path; rotation x y scaleX scaleY width height; colour
                        break;
                    case AttachmentType.Boundingbox:
                        Vertices(VarInt());
                        if (nonessential) Skip(4);
                        break;
                    case AttachmentType.Mesh:
                    {
                        VarInt(); Skip(4);                      // path, colour
                        int vertices = VarInt();
                        Skip(vertices * 2 * 4);                 // region UVs
                        Shorts();                               // triangles
                        Vertices(vertices);
                        VarInt();                               // hull
                        if (nonessential) { Shorts(); Skip(8); }
                        break;
                    }
                    case AttachmentType.Linkedmesh:
                        VarInt(); Skip(4); VarInt(); VarInt(); Skip(1);   // path, colour, skin, parent, inherit deform
                        if (nonessential) Skip(8);
                        break;
                    case AttachmentType.Path:
                    {
                        Skip(2);                                // closed, constant speed
                        int vertices = VarInt();
                        Vertices(vertices);
                        Skip(vertices / 3 * 4);                 // lengths
                        if (nonessential) Skip(4);
                        break;
                    }
                    case AttachmentType.Point:
                        Skip(12);
                        if (nonessential) Skip(4);
                        break;
                    case AttachmentType.Clipping:
                        VarInt();                               // end slot
                        Vertices(VarInt());
                        if (nonessential) Skip(4);
                        break;
                }
            }

            /// <summary>Steps over one animation's timelines; its duration (the latest last frame).</summary>
            public float Animation(SkeletonData data)
            {
                float duration = 0;
                void Last(float t) { if (t > duration) duration = t; }
                for (int i = 0, n = VarInt(); i < n; i++)                // slots
                {
                    VarInt();
                    for (int j = 0, c = VarInt(); j < c; j++)
                    {
                        int type = Byte(), frames = VarInt();
                        float t = 0;
                        switch (type)
                        {
                            case 0: for (int f = 0; f < frames; f++) { t = Float(); VarInt(); } Last(t); break;
                            case 1: for (int f = 0; f < frames; f++) { t = Float(); Skip(4); if (f < frames - 1) Curve(); } Last(t); break;
                            case 2: for (int f = 0; f < frames; f++) { t = Float(); Skip(8); if (f < frames - 1) Curve(); } Last(t); break;
                        }
                    }
                }
                for (int i = 0, n = VarInt(); i < n; i++)                // bones
                {
                    VarInt();
                    for (int j = 0, c = VarInt(); j < c; j++)
                    {
                        int type = Byte(), frames = VarInt();
                        float t = 0;
                        switch (type)
                        {
                            case 0: for (int f = 0; f < frames; f++) { t = Float(); Skip(4); if (f < frames - 1) Curve(); } Last(t); break;
                            case 1: case 2: case 3:
                                for (int f = 0; f < frames; f++) { t = Float(); Skip(8); if (f < frames - 1) Curve(); }
                                Last(t);
                                break;
                        }
                    }
                }
                for (int i = 0, n = VarInt(); i < n; i++)                // IK constraints
                {
                    VarInt();
                    int frames = VarInt();
                    float t = 0;
                    for (int f = 0; f < frames; f++) { t = Float(); Skip(4 + 4 + 1 + 1 + 1); if (f < frames - 1) Curve(); }
                    Last(t);
                }
                for (int i = 0, n = VarInt(); i < n; i++)                // transform constraints
                {
                    VarInt();
                    int frames = VarInt();
                    float t = 0;
                    for (int f = 0; f < frames; f++) { t = Float(); Skip(16); if (f < frames - 1) Curve(); }
                    Last(t);
                }
                for (int i = 0, n = VarInt(); i < n; i++)                // path constraints
                {
                    VarInt();
                    for (int j = 0, c = VarInt(); j < c; j++)
                    {
                        int type = (sbyte)Byte(), frames = VarInt();
                        float t = 0;
                        switch (type)
                        {
                            case 0: case 1: for (int f = 0; f < frames; f++) { t = Float(); Skip(4); if (f < frames - 1) Curve(); } Last(t); break;
                            case 2: for (int f = 0; f < frames; f++) { t = Float(); Skip(8); if (f < frames - 1) Curve(); } Last(t); break;
                        }
                    }
                }
                for (int i = 0, n = VarInt(); i < n; i++)                // deform
                {
                    VarInt();                                           // skin
                    for (int j = 0, c = VarInt(); j < c; j++)
                    {
                        VarInt();                                       // slot
                        for (int k = 0, a = VarInt(); k < a; k++)
                        {
                            VarInt();                                   // attachment
                            int frames = VarInt();
                            float t = 0;
                            for (int f = 0; f < frames; f++)
                            {
                                t = Float();
                                int end = VarInt();
                                if (end != 0) { VarInt(); Skip(end * 4); }
                                if (f < frames - 1) Curve();
                            }
                            Last(t);
                        }
                    }
                }
                {
                    int frames = VarInt();                              // draw order
                    float t = 0;
                    for (int f = 0; f < frames; f++)
                    {
                        t = Float();
                        for (int o = 0, c = VarInt(); o < c; o++) { VarInt(); VarInt(); }
                    }
                    if (frames > 0) Last(t);
                }
                {
                    int frames = VarInt();                              // events
                    float t = 0;
                    for (int f = 0; f < frames; f++)
                    {
                        t = Float();
                        var ev = data.events.Items[VarInt()];
                        VarInt(); Skip(4);                              // int, float
                        if (Byte() != 0) String();
                        if (ev.AudioPath != null) Skip(8);
                    }
                    if (frames > 0) Last(t);
                }
                return duration;
            }
        }

        // ---- U360_SPINE_VERIFY: the game's reader against this one, every part read

        static void Verify(SkeletonBinary self, byte[] bytes, SkeletonData lazy)
        {
            string what = lazy.hash ?? "?";
            try
            {
                var original = typeof(SkeletonBinary).GetMethod("ReadSkeletonData__u360_original", new[] { typeof(Stream) });
                var reader = new SkeletonBinary((AttachmentLoader)typeof(SkeletonBinary).GetField("attachmentLoader",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic).GetValue(self)) { Scale = self.Scale };
                var eager = (SkeletonData)original.Invoke(reader, new object[] { new MemoryStream(bytes, false) });
                // read every part here
                foreach (var s in lazy.skins) SkinAttachments(s);
                foreach (var a in lazy.animations) AnimationTimelines(a);
                var diffs = new List<string>();
                var seen = new HashSet<(object, object)>(new PairComparer());
                Compare(eager, lazy, "data", diffs, seen, 0);
                UnityEngine.Debug.Log($"SPINE verify {what}: {lazy.skins.Count} skins, {lazy.animations.Count} animations, "
                    + (diffs.Count == 0 ? "the same" : diffs.Count + " differences: " + string.Join("; ", diffs.GetRange(0, Math.Min(8, diffs.Count)))));
            }
            catch (Exception e)
            {
                UnityEngine.Debug.Log($"SPINE verify {what}: failed: {e}");
            }
        }

        sealed class PairComparer : IEqualityComparer<(object, object)>
        {
            public bool Equals((object, object) x, (object, object) y) => ReferenceEquals(x.Item1, y.Item1) && ReferenceEquals(x.Item2, y.Item2);
            public int GetHashCode((object, object) p) => RuntimeHelpers.GetHashCode(p.Item1) * 31 + RuntimeHelpers.GetHashCode(p.Item2);
        }

        static void Compare(object a, object b, string path, List<string> diffs, HashSet<(object, object)> seen, int depth)
        {
            if (diffs.Count > 50) return;
            if (a == null || b == null) { if (a != b) diffs.Add(path + ": null vs not"); return; }
            var t = a.GetType();
            if (t != b.GetType()) { diffs.Add(path + ": " + t.Name + " vs " + b.GetType().Name); return; }
            if (t.IsPrimitive || a is string || t.IsEnum || a is decimal) { if (!a.Equals(b)) diffs.Add(path + ": " + a + " vs " + b); return; }
            if (a is Array aa)
            {
                var ba = (Array)b;
                if (aa.Length != ba.Length) { diffs.Add(path + ": length " + aa.Length + " vs " + ba.Length); return; }
                for (int i = 0; i < aa.Length; i++) Compare(aa.GetValue(i), ba.GetValue(i), path + "[" + i + "]", diffs, seen, depth + 1);
                return;
            }
            // objects outside Spine (atlas pages' materials, textures): the same object
            string ns = t.Namespace ?? "";
            if (!ns.StartsWith("Spine", StringComparison.Ordinal) && !t.IsValueType && !(t.IsGenericType && ns.StartsWith("System.Collections", StringComparison.Ordinal)))
            {
                if (!ReferenceEquals(a, b) && !a.Equals(b)) diffs.Add(path + ": different " + t.Name);
                return;
            }
            if (!t.IsValueType && !seen.Add((a, b))) return;
            if (depth > 40) return;
            if (a is System.Collections.IDictionary da)
            {
                var db = (System.Collections.IDictionary)b;
                if (da.Count != db.Count) { diffs.Add(path + ": count " + da.Count + " vs " + db.Count); return; }
                foreach (System.Collections.DictionaryEntry e in da)
                {
                    if (!db.Contains(e.Key)) { diffs.Add(path + ": key " + e.Key + " missing"); continue; }
                    Compare(e.Value, db[e.Key], path + "{" + e.Key + "}", diffs, seen, depth + 1);
                }
                return;
            }
            if (a is System.Collections.IEnumerable && !(a is System.Collections.IDictionary) && t.IsGenericType && ns.StartsWith("System.Collections", StringComparison.Ordinal))
            {
                var la = new List<object>(); foreach (var x in (System.Collections.IEnumerable)a) la.Add(x);
                var lb = new List<object>(); foreach (var x in (System.Collections.IEnumerable)b) lb.Add(x);
                if (la.Count != lb.Count) { diffs.Add(path + ": count " + la.Count + " vs " + lb.Count); return; }
                if (t.Name.StartsWith("HashSet", StringComparison.Ordinal))
                {
                    // timelineIds: a deform timeline's id is (Deform << 27) + its attachment's id + its slot, and the
                    // attachment ids differ (see VertexAttachment.id below): those are compared by count (6: TimelineType.Deform)
                    foreach (var x in la)
                        if (!(x is int v && v >> 27 == 6) && !lb.Contains(x)) diffs.Add(path + ": missing " + x);
                    return;
                }
                for (int i = 0; i < la.Count; i++) Compare(la[i], lb[i], path + "[" + i + "]", diffs, seen, depth + 1);
                return;
            }
            for (var ct = t; ct != null && ct != typeof(object); ct = ct.BaseType)
                foreach (var f in ct.GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public
                                               | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.DeclaredOnly))
                {
                    // VertexAttachment.id: numbered from a global counter as attachments are made (the two readers
                    // make them in a different order)
                    if (ct == typeof(VertexAttachment) && f.Name == "id") continue;
                    if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(ExposedList<>) && f.Name == "version") continue;
                    object va = f.GetValue(a), vb = f.GetValue(b);
                    if (f.Name == "Items" && t.IsGenericType && t.GetGenericTypeDefinition() == typeof(ExposedList<>))
                    {
                        int count = (int)t.GetField("Count").GetValue(a);
                        if (count != (int)t.GetField("Count").GetValue(b)) { diffs.Add(path + ": count differs"); return; }
                        var ia = (Array)va; var ib = (Array)vb;
                        for (int i = 0; i < count; i++) Compare(ia.GetValue(i), ib.GetValue(i), path + "[" + i + "]", diffs, seen, depth + 1);
                        continue;
                    }
                    Compare(va, vb, path + "." + f.Name, diffs, seen, depth + 1);
                }
        }
    }
}
