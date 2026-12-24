using System;
using System.Runtime.InteropServices;
using System.Text;

namespace ImagineVR
{
    /// <summary>What came of asking for the key that is kept, or of keeping or forgetting one.</summary>
    public enum KeyAnswer
    {
        Done,
        /// <summary>There is none, which is no error.</summary>
        NotThere,
        /// <summary>The Keychain is locked, and nobody could be asked to unlock it.</summary>
        Locked,
        /// <summary>Whoever was asked said no, or the Keychain did: the key was kept by another program, or by another build of this one.</summary>
        Refused,
        /// <summary>There is no Keychain here that could be used.</summary>
        Unavailable
    }

    /// <summary>Where the key is kept from one day to the next. It may ask the user something first and take as long as they do, so it is never asked from the main thread.</summary>
    public interface IKeyStore
    {
        KeyAnswer Read(out string key);
        KeyAnswer Keep(string key);
        KeyAnswer Forget();
    }

    /// <summary>For a computer with no Keychain, and for tests and pictures, which have no business in anybody's.</summary>
    public sealed class NoKeychain : IKeyStore
    {
        public KeyAnswer Read(out string key) { key = null; return KeyAnswer.Unavailable; }
        public KeyAnswer Keep(string key) => KeyAnswer.Unavailable;
        public KeyAnswer Forget() => KeyAnswer.Unavailable;
    }

#if UNITY_EDITOR_OSX || UNITY_STANDALONE_OSX && !UNITY_EDITOR
    /// <summary>
    /// One password in the user's Keychain, by the Security framework itself (docs/desktop-service.md, "The key"): no plug-in, and never the
    /// `security` command, whose arguments every program can read. An app that is signed with a team has the newer keychain, where the key
    /// is there only while the Mac is unlocked, and only on this Mac. Any other build has the login keychain, which has no such setting.
    /// What is made here of Core Foundation is let go of here, however it goes.
    /// </summary>
    public sealed class MacKeychain : IKeyStore
    {
        const string CF = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation", Security = "/System/Library/Frameworks/Security.framework/Security";
        [DllImport(CF)] static extern void CFRelease(IntPtr it);
        [DllImport(CF)] static extern IntPtr CFDictionaryCreateMutable(IntPtr allocator, IntPtr capacity, IntPtr keys, IntPtr values);
        [DllImport(CF)] static extern void CFDictionarySetValue(IntPtr into, IntPtr key, IntPtr value);
        [DllImport(CF)] static extern IntPtr CFStringCreateWithBytes(IntPtr allocator, byte[] bytes, IntPtr count, uint encoding, byte external);
        [DllImport(CF)] static extern IntPtr CFDataCreate(IntPtr allocator, byte[] bytes, IntPtr count);
        [DllImport(CF)] static extern IntPtr CFDataGetLength(IntPtr data);
        [DllImport(CF)] static extern IntPtr CFDataGetBytePtr(IntPtr data);
        [DllImport(CF)] static extern IntPtr CFArrayCreate(IntPtr allocator, IntPtr[] values, IntPtr count, IntPtr calls);
        [DllImport(Security)] static extern int SecItemAdd(IntPtr attributes, IntPtr result);
        [DllImport(Security)] static extern int SecItemUpdate(IntPtr query, IntPtr attributes);
        [DllImport(Security)] static extern int SecItemCopyMatching(IntPtr query, out IntPtr result);
        [DllImport(Security)] static extern int SecItemDelete(IntPtr query);
        [DllImport(Security)] static extern int SecKeychainGetStatus(IntPtr keychain, out uint status);
        [DllImport("/usr/lib/libSystem.dylib")] static extern IntPtr dlopen(string path, int mode);
        [DllImport("/usr/lib/libSystem.dylib")] static extern IntPtr dlsym(IntPtr library, string name);

        const uint Utf8 = 0x08000100;
        const int Lazy = 1;
        const uint Unlocked = 1;
        const int NotFound = -25300, NoEntitlement = -34018, NoInteraction = -25308, AuthFailed = -25293, Cancelled = -128, ReadOnly = -25292, NotPermitted = -61;

        readonly string _service;
        readonly IntPtr _file;
        bool _login;        // there is no newer one for this app: it was asked, and has not the signature for it
        bool _others;       // the one that is there is not for this app to read, which it would not be with another key in it either

        /// <summary>`file`: a SecKeychainRef of a keychain file to use in place of the user's own, for a trial.</summary>
        public MacKeychain(string app, IntPtr file = default)
        {
            _service = app + ".openrouter";
            _file = file;
            _login = file != IntPtr.Zero;
        }

        /// <summary>One of the names that a framework exports: where it lies, and what lies there.</summary>
        static IntPtr Where(string framework, string name)
        {
            IntPtr at = dlsym(dlopen(framework, Lazy), name);
            return at != IntPtr.Zero ? at : throw new EntryPointNotFoundException(name);
        }

        static IntPtr Of(string framework, string name) => Marshal.ReadIntPtr(Where(framework, name));

        /// <summary>A CFDictionary that is being filled. It holds on to what is in it, and what was made for it is let go of with it.</summary>
        sealed class Filled : IDisposable
        {
            public readonly IntPtr It = CFDictionaryCreateMutable(IntPtr.Zero, IntPtr.Zero, Where(CF, "kCFTypeDictionaryKeyCallBacks"), Where(CF, "kCFTypeDictionaryValueCallBacks"));

            public Filled Put(string name, IntPtr value) { CFDictionarySetValue(It, Of(Security, name), value); return this; }
            public Filled Put(string name, string constant) => Put(name, Of(Security, constant));
            public Filled Put(string name, bool value) => Put(name, Of(CF, value ? "kCFBooleanTrue" : "kCFBooleanFalse"));

            public Filled Made(string name, IntPtr value)
            {
                if (value == IntPtr.Zero) throw new OutOfMemoryException();
                Put(name, value);
                CFRelease(value);
                return this;
            }

            public Filled Text(string name, string value)
            {
                byte[] bytes = Encoding.UTF8.GetBytes(value);
                return Made(name, CFStringCreateWithBytes(IntPtr.Zero, bytes, (IntPtr)bytes.Length, Utf8, 0));
            }

            public Filled Secret(string key)
            {
                byte[] bytes = Encoding.UTF8.GetBytes(key);
                try { return Made("kSecValueData", CFDataCreate(IntPtr.Zero, bytes, (IntPtr)bytes.Length)); }
                finally { Array.Clear(bytes, 0, bytes.Length); }
            }

            public void Dispose() { CFRelease(It); }
        }

        /// <summary>The one password that is ours. `made`: it is about to be, and not looked for.</summary>
        Filled Ours(bool made = false)
        {
            var it = new Filled().Put("kSecClass", "kSecClassGenericPassword").Text("kSecAttrService", _service).Text("kSecAttrAccount", "openrouter").Put("kSecAttrSynchronizable", false);
            if (!_login) it.Put("kSecUseDataProtectionKeychain", true);
            if (_file == IntPtr.Zero) return it;
            if (made) return it.Put("kSecUseKeychain", _file);
            return it.Made("kSecMatchSearchList", CFArrayCreate(IntPtr.Zero, new[] { _file }, (IntPtr)1, Where(CF, "kCFTypeArrayCallBacks")));
        }

        /// <summary>Asks the newer one, and the login keychain where this app may not have that.</summary>
        KeyAnswer Ask(Func<int> how)
        {
            try
            {
                int status = how();
                if (status == NoEntitlement && !_login)
                {
                    _login = true;
                    status = how();
                }
                return Means(status, Open);
            }
            catch (Exception e) when (e is DllNotFoundException || e is EntryPointNotFoundException) { return KeyAnswer.Unavailable; }
        }

        /// <summary>Whether the keychain that is used is unlocked, or null: there is none. The system says "not allowed" for all three.</summary>
        bool? Open()
        {
            if (!_login) return true;       // it is open whenever the Mac is
            return SecKeychainGetStatus(_file, out uint status) == 0 ? (status & Unlocked) != 0 : (bool?)null;
        }

        /// <summary>What a number of the system's means for whoever wants to keep a key. `open` is asked only when the number doesn't say.</summary>
        public static KeyAnswer Means(int status, Func<bool?> open)
        {
            switch (status)
            {
                case 0: return KeyAnswer.Done;
                case NotFound: return KeyAnswer.NotThere;
                case ReadOnly: case NotPermitted: return KeyAnswer.Refused;
                case AuthFailed: case Cancelled: case NoInteraction:
                    bool? unlocked = open();
                    return unlocked == null ? KeyAnswer.Unavailable : unlocked == false ? KeyAnswer.Locked : KeyAnswer.Refused;
                default: return KeyAnswer.Unavailable;
            }
        }

        public KeyAnswer Read(out string key)
        {
            string found = null;
            KeyAnswer answer = Ask(() =>
            {
                using (Filled query = Ours().Put("kSecReturnData", true).Put("kSecMatchLimit", "kSecMatchLimitOne"))
                {
                    int status = SecItemCopyMatching(query.It, out IntPtr data);
                    if (status != 0 || data == IntPtr.Zero) return status != 0 ? status : NotFound;
                    var bytes = new byte[(int)CFDataGetLength(data)];
                    if (bytes.Length > 0) Marshal.Copy(CFDataGetBytePtr(data), bytes, 0, bytes.Length);
                    CFRelease(data);
                    found = Encoding.UTF8.GetString(bytes);
                    Array.Clear(bytes, 0, bytes.Length);
                    return 0;
                }
            });
            key = found;
            _others = answer == KeyAnswer.Refused;
            return answer;
        }

        public KeyAnswer Keep(string key) => Ask(() =>
        {
            if (_others) using (Filled query = Ours()) SecItemDelete(query.It);
            int status;
            using (Filled query = Ours())
            using (Filled change = new Filled().Secret(key)) status = SecItemUpdate(query.It, change.It);
            if (status != NotFound) return status;
            using (Filled item = Ours(true).Secret(key).Text("kSecAttrLabel", "ImagineVR: OpenRouter key"))
            {
                if (!_login) item.Put("kSecAttrAccessible", "kSecAttrAccessibleWhenUnlockedThisDeviceOnly");
                return SecItemAdd(item.It, IntPtr.Zero);
            }
        });

        public KeyAnswer Forget() => Ask(() => { using (Filled query = Ours()) return SecItemDelete(query.It); });
    }
#endif
}
