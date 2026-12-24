using System;
using System.IO;
using System.Threading;

namespace PcLink
{
    // Compile without any *.local.cs files. No DNS lookup or service is needed.
    internal static class DeploymentTests
    {
        static int Main()
        {
            if (Deployment.IsConfigured || Updater.Enabled || UpdateKey.PublicXml != ""
                || !Deployment.Host.EndsWith(".invalid", StringComparison.Ordinal))
                throw new Exception("Unconfigured builds must be offline.");
            try { Deployment.RequireConfigured(); return 1; }
            catch (InvalidOperationException) { Console.WriteLine("PASS unconfigured login rejected"); }
            try { Updater.Check(CancellationToken.None).GetAwaiter().GetResult(); return 2; }
            catch (InvalidDataException) { Console.WriteLine("PASS unconfigured updates rejected"); }
            return 0;
        }
    }
}
