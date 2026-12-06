// Phase 0 MIG-02: run v1.3.0's own package checks (AppUpdateManager.ExtractAppZipSafely +
// ValidateStagedAppDirectory, compiled unchanged from src/) against candidate v2 zips.
using System;
using System.IO;

namespace Mig02Check
{
    internal static class Program
    {
        // args: <zip> <expectedVersion> <scratchDir>
        private static int Main(string[] args)
        {
            string zip = args[0], version = args[1], dir = args[2];
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
            Directory.CreateDirectory(dir);
            try
            {
                AppUpdateManager.ExtractAppZipSafely(zip, dir);
                Console.WriteLine("extract: OK");
                AppUpdateManager.ValidateStagedAppDirectory(dir, version);
                Console.WriteLine("validate: OK");
                return 0;
            }
            catch (Exception ex)
            {
                Console.WriteLine("REJECTED: " + ex.Message);
                return 1;
            }
        }
    }
}
