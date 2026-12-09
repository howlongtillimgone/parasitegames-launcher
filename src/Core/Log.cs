// The launcher's log file. Every other file calls Log.Write / Log.Error, so it must never throw and never leak a secret.
using System;
using System.IO;
using System.Text.RegularExpressions;

namespace ParasiteGames.Launcher.Core
{
    /// <summary>%LOCALAPPDATA%\ParasiteGames\Launcher\launcher.log (one previous copy kept). Never writes tokens or links' signatures.
    /// Safe to call from any thread.</summary>
    public static class Log
    {
        static readonly object Gate = new object();   // one writer at a time (downloads, the UI and timers all log)
        // Query-string style secrets: session tokens, OAuth codes and PKCE verifiers, and the signature parts of signed
        // download links (Azure SAS "sig", "se", "sp"... and AWS "X-Amz-..."). The value is replaced, the name stays.
        static readonly Regex Secret = new Regex(@"\b(token|code|verifier|sig|se|sp|skoid|sktid|skt|ske|sks|skv|sv|sr|X-Amz-[A-Za-z]+|hmac|jwt)=[^&\s""]+",
                                                 RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static bool rolled;   // the size check below runs once per start, not on every line

        /// <summary>Appends one timestamped line, with anything that looks like a secret blanked out. Never throws.</summary>
        public static void Write(string text)
        {
            try
            {
                lock (Gate)
                {
                    Directory.CreateDirectory(Paths.Data);
                    if (!rolled)
                    {
                        // Over 2 MB: keep the old log as .log.old (one previous copy), and if it is still big start afresh.
                        rolled = true;
                        if (File.Exists(Paths.LogFile) && new FileInfo(Paths.LogFile).Length > 2 * 1024 * 1024)
                            File.Copy(Paths.LogFile, Paths.LogFile + ".old", true);
                        if (File.Exists(Paths.LogFile) && new FileInfo(Paths.LogFile).Length > 2 * 1024 * 1024)
                            File.Delete(Paths.LogFile);
                    }
                    File.AppendAllText(Paths.LogFile, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {Secret.Replace(text, "$1=…")}{Environment.NewLine}");
                }
            }
            catch (Exception) { /* a log that can't be written mustn't stop anything */ }
        }

        /// <summary>Logs a failure as "ERROR what: ExceptionType: message" (no stack trace).</summary>
        public static void Error(string what, Exception e) => Write($"ERROR {what}: {e.GetType().Name}: {e.Message}");
    }
}
