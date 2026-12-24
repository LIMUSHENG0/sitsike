// Offline only. Build with src/Deployment.cs, src/Updater.cs and either /define:UPDATE_MOCK
// (ephemeral keys, no arguments) or src/UpdateKey.cs and src/UpdateKey.local.cs (manifest and installer).
using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace PcLink
{
#if UPDATE_MOCK
    internal static class UpdateKey { internal static string PublicXml; }
#endif
    static class UpdateTests
    {
        static int checks;
        static readonly JavaScriptSerializer Json = new JavaScriptSerializer();

        static void Pass(bool ok, string test)
        {
            if (!ok) throw new Exception(test);
            checks++;
            Console.WriteLine("PASS " + test);
        }

        static void Reject(Action action, string test)
        {
            try { action(); }
            catch (InvalidDataException) { Pass(true, test); return; }
            throw new Exception("Unexpected success " + test);
        }

        static byte[] Encode(object obj)
        {
            return Encoding.UTF8.GetBytes(Json.Serialize(obj));
        }

        static void Exercise(byte[] envelope, byte[] package)
        {
            var info = Updater.Authenticate(envelope);
            Pass(info.Size == package.Length && !String.IsNullOrEmpty(info.Version), "authenticate signed metadata " + info.Version);
            var offered = new Version(info.Version + ".0");
            Pass(Updater.IsNewer(info, new Version(0, 0, 0, 0)), "new release");
            Pass(!Updater.IsNewer(info, offered), "same version");
            Reject(() => Updater.IsNewer(info, new Version(65535,65535,65535,1)), "downgrade");
            Updater.VerifyInstaller(info, new MemoryStream(package));
            Pass(true, "complete package");
            package[package.Length - 1] ^= 1;
            Reject(() => Updater.VerifyInstaller(info, new MemoryStream(package)), "modified package");
            Reject(() => Updater.VerifyInstaller(info, new MemoryStream(package, 0, package.Length - 1)), "truncated package");
            foreach (string field in new[] { "payload", "signature" })
            {
                var parts = Json.Deserialize<Dictionary<string, string>>(Encoding.UTF8.GetString(envelope));
                var bytes = Convert.FromBase64String(parts[field]);
                bytes[bytes.Length / 2] ^= 1;
                parts[field] = Convert.ToBase64String(bytes);
                Reject(() => Updater.Authenticate(Encode(parts)), "modified " + field);
            }
            Reject(() => Updater.Authenticate(new byte[32769]), "oversized metadata");
            Reject(() => Updater.Authenticate(Encoding.UTF8.GetBytes("{}")), "empty metadata");
            try
            {
                Updater.Download(info, null, new CancellationToken(true)).GetAwaiter().GetResult();
                throw new Exception("Cancellation ignored");
            }
            catch (OperationCanceledException) { Pass(true, "cancel before download"); }
        }

        public static int Main(string[] args)
        {
#if UPDATE_MOCK
            using (var rsa = new RSACryptoServiceProvider(2048, new CspParameters(24) {
                Flags = CspProviderFlags.CreateEphemeralKey
            }))
            using (var sha = SHA256.Create())
            {
                rsa.PersistKeyInCsp = false;
                UpdateKey.PublicXml = rsa.ToXmlString(false);
                byte[] package = Encoding.UTF8.GetBytes("offline test package");
                var fields = new Dictionary<string,object> {
                    { "version", "2.3.1" }, { "size", package.Length },
                    { "notes", "修复测试\n更新说明" }, { "channel", "stable" }, { "platform", "windows-x64" },
                    { "sha256", BitConverter.ToString(sha.ComputeHash(package)).Replace("-", "").ToLowerInvariant() }
                };
                Func<byte[]> sign = () => {
                    var bytes = Encode(fields);
                    return Encode(new {
                        payload = Convert.ToBase64String(bytes),
                        signature = Convert.ToBase64String(rsa.SignHash(sha.ComputeHash(bytes), CryptoConfig.MapNameToOID("SHA256")))
                    });
                };
                Exercise(sign(), package);
                foreach (var bad in new Dictionary<string,object> {
                    { "version", "2.4.0&url=redirect" }, { "platform", "windows-x86" },
                    { "channel", "preview" }, { "size", 200000000 }, { "notes", new String('x',1001) },
                    { "sha256", new String('a',63) }
                })
                {
                    var original = fields[bad.Key];
                    fields[bad.Key] = bad.Value;
                    Reject(() => Updater.Authenticate(sign()), "signed but invalid " + bad.Key);
                    fields[bad.Key] = original;
                }
            }
#else
            if (args.Length != 2) throw new ArgumentException("Pass the signed stable.json and installer paths.");
            Exercise(File.ReadAllBytes(args[0]), File.ReadAllBytes(args[1]));
#endif
            Console.WriteLine("checks " + checks);
            return 0;
        }
    }
}
