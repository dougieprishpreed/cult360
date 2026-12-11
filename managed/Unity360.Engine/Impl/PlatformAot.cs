using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Threading;

namespace Unity360.Engine
{
    /// <summary>
    /// Game calls the console player (NativeAOT on wasi: one thread, System.Security.Cryptography a
    /// PlatformNotSupported stub, no assembly references in its metadata) can't make as they are. The patcher's
    /// scoped replacements point them here, in the game types that need them alone; the JIT player (Windows) takes
    /// the same paths, so the PC oracle runs what the console runs.
    /// </summary>
    public static partial class Platform
    {
        static readonly bool OnPc = OperatingSystem.IsWindows();

        // ---- Threads: a game thread that does one piece of work runs it to its end where it is started

        static readonly ConditionalWeakTable<Thread, ThreadStart> threadWork = new();
        static int threadsRunInline;

        /// <summary>new Thread(start) in a scoped game type (the save writer's MessagePack write). The console's thread
        /// object never starts (Thread.Start throws on single-threaded wasi): its work is kept for StartThread.</summary>
        public static Thread NewThread(ThreadStart start)
        {
            var t = new Thread(start);
            if (!OnPc) threadWork.AddOrUpdate(t, start);
            return t;
        }

        /// <summary>Thread.Start: on the PC a real thread; on the console the work runs now, to its end, on the game
        /// thread (its unhandled exception logged, as Unity's player logs a thread's). Only for threads whose work ends:
        /// the patcher scopes these replacements to such types.</summary>
        public static void StartThread(Thread t)
        {
            if (OnPc || !threadWork.TryGetValue(t, out var work))
            {
                t.Start();
                return;
            }
            threadWork.Remove(t);
            if (threadsRunInline++ < 3) Log.Line("THREAD " + (t.Name ?? "(unnamed)") + ": its work runs on the game thread (single-threaded player)");
            try { work(); }
            catch (Exception e) { Log.Line("THREAD exception: " + e); }
        }

        /// <summary>AstarPath.CalculateThreadCount in AstarPath (the patcher's scoped replacement; its ThreadCount
        /// argument is an enum, an int on the stack): no path threads, on the PC too, so its checks run as the
        /// console's do.</summary>
        public static int NoPathThreads(int count) => 0;

        // ---- InputSystem's custom types (InputManager.RegisterCustomTypes)

        static bool inputTypesCounted;

        /// <summary>Assembly.GetReferencedAssemblies in InputSystem's InputManager: it registers the processors,
        /// interactions and composites of every assembly that references InputSystem. NativeAOT keeps no assembly
        /// references (PlatformNotSupportedException, so InputSystem never initialized): the console answers none, which
        /// registers what the PC registers while no game assembly defines such a type. The PC counts them once.</summary>
        public static System.Reflection.AssemblyName[] ReferencedAssemblies(System.Reflection.Assembly a)
        {
            if (!OnPc) return Array.Empty<System.Reflection.AssemblyName>();
            var refs = a.GetReferencedAssemblies();
            if (!inputTypesCounted)
            {
                inputTypesCounted = true;
                int custom = 0;
                foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
                {
                    if (asm.GetName().Name == "Unity.InputSystem") continue;
                    bool uses = false;
                    foreach (var r in asm.GetReferencedAssemblies()) uses |= r.Name == "Unity.InputSystem";
                    if (!uses) continue;
                    Type[] types;
                    try { types = asm.GetTypes(); } catch (System.Reflection.ReflectionTypeLoadException e) { types = Array.FindAll(e.Types, x => x != null)!; }
                    foreach (var t in types)
                        if (t.IsClass && !t.IsAbstract && !t.IsGenericType && IsCustomInputType(t))
                        {
                            custom++;
                            Log.Line("INPUTSYSTEM custom type " + t.FullName + " in " + asm.GetName().Name + ": the console player registers none");
                        }
                }
                Log.Line("INPUTSYSTEM custom input types outside InputSystem: " + custom + (custom == 0 ? " (the console's answer registers the same)" : ""));
            }
            return refs;
        }

        static bool IsCustomInputType(Type t)
        {
            for (var b = t.BaseType; b != null; b = b.BaseType)
                if (b.FullName is "UnityEngine.InputSystem.InputProcessor" or "UnityEngine.InputSystem.InputBindingComposite") return true;
            foreach (var i in t.GetInterfaces())
                if (i.FullName == "UnityEngine.InputSystem.IInputInteraction") return true;
            return false;
        }

        // ---- The save writer's AES (MMJsonDataReadWriter: AES-128-CBC with PKCS7, the key and IV stored in the file)

        [ThreadStatic] static byte[]? aesIV;
        static readonly Random rng = new();

        /// <summary>Aes.Create(): no BCL object (its constructor throws on wasi); the receiver of the calls below is
        /// this null. Each Create makes a new IV, as each BCL Aes generates its own.</summary>
        public static Aes AesCreate()
        {
            aesIV = new byte[16];
            lock (rng) rng.NextBytes(aesIV);
            SaveCrypto.SelfCheck();
            return null!;
        }

        /// <summary>SymmetricAlgorithm.IV of the last AesCreate (a copy, as the BCL's getter gives).</summary>
        public static byte[] AesIV(SymmetricAlgorithm self)
        {
            if (aesIV == null) AesCreate();
            return (byte[])aesIV!.Clone();
        }

        public static ICryptoTransform AesEncryptor(SymmetricAlgorithm self, byte[] key, byte[] iv) => new SaveCrypto.CbcTransform(key, iv, true);

        public static ICryptoTransform AesDecryptor(SymmetricAlgorithm self, byte[] key, byte[] iv) => new SaveCrypto.CbcTransform(key, iv, false);

        /// <summary>new CryptoStream(stream, transform, mode): the patcher retypes the game's CryptoStream locals to
        /// this stream.</summary>
        public static SaveCrypto.CbcStream NewCryptoStream(Stream inner, ICryptoTransform transform, CryptoStreamMode mode) =>
            new SaveCrypto.CbcStream(inner, (SaveCrypto.CbcTransform)transform, mode == CryptoStreamMode.Write);

#pragma warning disable SYSLIB0023
        /// <summary>new RNGCryptoServiceProvider(): null, like AesCreate; GetBytes below fills its buffers.</summary>
        public static RNGCryptoServiceProvider NewRng() => null!;
#pragma warning restore SYSLIB0023

        public static void RngGetBytes(RandomNumberGenerator self, byte[] data)
        {
            lock (rng) rng.NextBytes(data);
        }
    }
}
