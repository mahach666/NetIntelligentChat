using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Localization;

namespace NetIntelligentChat.Core.Acp
{
    /// <summary>
    /// Compares the installed program of an npm catalog entry (the one the chat would start) with the newest version in the npm registry, and offers
    /// to update it. The installed version is read from files; the program is never started to ask for it.
    /// </summary>
    public static class EngineUpdateCheck
    {
        public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(15);

        private const int MaxAnswerBytes = 256 * 1024;
        private const string Registry = "https://registry.npmjs.org/";
        private const string ClaudeCode = "claude-code";

        private static readonly Regex PackagePattern = new Regex(@"^(@[a-z0-9][a-z0-9._~-]*/)?[a-z0-9][a-z0-9._~-]*$", RegexOptions.CultureInvariant);

        // The fourth part of a file version ("2.1.357.0") is accepted when it is zero.
        private static readonly Regex VersionPattern = new Regex(
            @"^v?(\d{1,9})\.(\d{1,9})\.(\d{1,9})(?:\.0)?(?:-([0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?(?:\+[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?$",
            RegexOptions.CultureInvariant);

        private static readonly Regex PlainVersionPattern = new Regex(@"^\d{1,9}\.\d{1,9}\.\d{1,9}$", RegexOptions.CultureInvariant);

        /// <param name="run">Runs a plan (the installer, or the program's own update command). Null: <see cref="EngineInstaller.RunAsync"/>. Tests replace it.</param>
        /// <returns>Null when there is nothing to compare: not a catalog entry, not an npm package, not installed, or run through npx.</returns>
        /// <exception cref="InvalidOperationException">The registry could not be asked or answered something unusable. The text is shown to the user.</exception>
        public static async Task<ChatUpdate> CheckAsync(
            CliEngine engine,
            EngineBuildContext context,
            Func<HttpClient> http,
            Action<string, object> log,
            CancellationToken cancellation,
            Func<EngineInstallPlan, CancellationToken, Task<EngineInstallResult>> run = null)
        {
            if (engine == null)
                throw new ArgumentNullException(nameof(engine));
            if (context == null)
                throw new ArgumentNullException(nameof(context));
            if (http == null)
                throw new ArgumentNullException(nameof(http));

            if (CliCatalog.Find(context.Catalog ?? CliCatalog.BuiltIn, engine.Id) == null)
                return null;
            var package = PackageName(engine.NpxPackage);
            if (package == null)
                return null;
            var resolution = CliLauncher.Resolve(engine, context.Settings, context.PathVariable, context.ExtraDirectories, context.Locate);
            if (resolution.Availability != CliAvailability.Installed) // npx takes care of the version itself
                return null;

            var found = resolution.FileName;
            var name = engine.Name;
            var installed = Parse(InstalledVersion(found, package));
            if (installed == null)
                return new ChatUpdate(Loc.F("Could not find out which version of {0} is installed, so it cannot be compared with the newest one.", name));

            var newest = await NewestVersionAsync(package, name, http, cancellation).ConfigureAwait(false);
            var own = IsUnder(found, EngineInstaller.PrefixOf(context.Paths));
            log?.Invoke("engine-update", new { engine = engine.Id, installed = installed.Text, newest = newest.Text, own });

            if (Compare(newest, installed) <= 0)
                return new ChatUpdate(Loc.F("{0} {1} is up to date.", name, installed.Text));

            var available = Loc.F("{0} {1} is available (installed: {2}).", name, newest.Text, installed.Text);
            EngineInstallPlan plan;
            string question;
            if (own)
            {
                plan = EngineInstaller.Plan(engine, context.Paths, context.PathVariable, context.ExtraDirectories);
                if (!plan.Allowed)
                    return new ChatUpdate(available + " " + plan.Reason);
                question = Loc.F("This will install {0} for your account only, into:\n{1}\n\nThis is what will happen:\n\n{2}", name, plan.Destination ?? plan.Prefix, plan.CommandLine);
            }
            else if (string.Equals(engine.Id, ClaudeCode, StringComparison.OrdinalIgnoreCase))
            {
                // Another copy is updated by the program itself, the way its installer set it up.
                plan = new EngineInstallPlan
                {
                    Allowed = true,
                    FileName = found,
                    Arguments = new[] { "update" },
                    Prefix = Path.Combine(context.Paths.Root, "engines"),
                    Destination = Path.GetDirectoryName(found),
                };
                question = Loc.F("This will update {0} where it is installed:\n{1}\n\nThis is what will happen:\n\n{2}", name, plan.Destination, plan.CommandLine);
            }
            else
            {
                return new ChatUpdate(available + " " + Loc.T("The chat did not install it: update it the way you installed it."));
            }

            run = run ?? ((p, token) => EngineInstaller.RunAsync(p, EngineInstaller.DefaultTimeout, token));
            return new ChatUpdate(available, question + "\n\n" + Loc.T("Continue?"), token => InstallAsync(plan, run, found, package, name, installed, log, token));
        }

        private static async Task<string> InstallAsync(
            EngineInstallPlan plan, Func<EngineInstallPlan, CancellationToken, Task<EngineInstallResult>> run,
            string found, string package, string name, SemVer before, Action<string, object> log, CancellationToken cancellation)
        {
            EngineInstallResult result;
            try
            {
                result = await run(plan, cancellation).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is InvalidOperationException || ex is IOException || ex is Win32Exception)
            {
                throw new InvalidOperationException(Failure(name, ex.Message), ex);
            }
            if (!result.Succeeded)
                throw new InvalidOperationException(Failure(name, Tail(result.Output)));

            var after = Parse(InstalledVersion(found, package));
            log?.Invoke("engine-update", new { installed = before.Text, now = after?.Text });
            if (after == null)
                return Loc.F("{0} was updated, but its new version could not be read.", name);
            if (Compare(after, before) > 0)
                return Loc.F("{0} was updated to {1}.", name, after.Text);

            var tail = Tail(result.Output);
            return Loc.F("{0} is still at version {1} after the update.", name, after.Text) + " " + CloseOthers()
                + (tail.Length == 0 ? "" : "\n" + tail);
        }

        private static string CloseOthers() => Loc.T("Close other windows that use the program and try again.");

        private static string Failure(string name, string reason) => Loc.F("The update of {0} failed: {1}", name, reason) + " " + CloseOthers();

        /// <summary>The last lines of the output of a program, short enough for a message.</summary>
        private static string Tail(string output)
        {
            var lines = (output ?? "").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToArray();
            var text = string.Join("\n", lines.Skip(Math.Max(0, lines.Length - 6)));
            return text.Length > 600 ? text.Substring(text.Length - 600) : text;
        }

        // ---- the installed version ----

        /// <summary>
        /// The version of the installed program as text, or null when it cannot be told without starting it: the <c>package.json</c> of the npm package
        /// (next to the shim, or around a program inside the package), otherwise the version of the <c>.exe</c> file.
        /// </summary>
        public static string InstalledVersion(string program, string package)
        {
            if (string.IsNullOrEmpty(program) || string.IsNullOrEmpty(package))
                return null;
            var directory = Path.GetDirectoryName(program);
            if (directory == null)
                return null;

            var candidates = new[] { Path.Combine(directory, "node_modules", package.Replace('/', Path.DirectorySeparatorChar), "package.json") }
                .Concat(Ancestors(directory, 4).Select(d => Path.Combine(d, "package.json")));
            foreach (var candidate in candidates)
            {
                var version = PackageVersion(candidate, package);
                if (version != null)
                    return version;
            }

            if (!program.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                return null;
            try
            {
                var info = FileVersionInfo.GetVersionInfo(program);
                return new[] { info.ProductVersion, info.FileVersion }.Select(Parse).FirstOrDefault(v => v != null)?.Text;
            }
            catch (IOException)
            {
                return null; // gone or locked: the version is not known
            }
        }

        private static System.Collections.Generic.IEnumerable<string> Ancestors(string directory, int count)
        {
            for (var d = directory; d != null && count > 0; d = Path.GetDirectoryName(d), count--)
                yield return d;
        }

        private static string PackageVersion(string file, string package)
        {
            if (!File.Exists(file))
                return null;
            try
            {
                var json = JObject.Parse(File.ReadAllText(file));
                var named = json["name"];
                var version = json["version"];
                if (named?.Type != JTokenType.String || (string)named != package || version?.Type != JTokenType.String)
                    return null;
                return Parse((string)version)?.Text;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException)
            {
                return null; // a package.json that cannot be read tells nothing
            }
        }

        private static bool IsUnder(string file, string folder)
        {
            var root = Path.GetFullPath(folder).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
            return Path.GetFullPath(file).StartsWith(root, StringComparison.OrdinalIgnoreCase);
        }

        // ---- the newest version ----

        /// <summary>The name of the package without a version, or null when the entry pins a version or the name is not a valid npm name.</summary>
        internal static string PackageName(string npxPackage)
        {
            var name = (npxPackage ?? "").Trim();
            return PackagePattern.IsMatch(name) ? name : null;
        }

        private static async Task<SemVer> NewestVersionAsync(string package, string name, Func<HttpClient> http, CancellationToken cancellation)
        {
            string Segment(string s) => s.StartsWith("@") ? "@" + Uri.EscapeDataString(s.Substring(1)) : Uri.EscapeDataString(s);
            var url = Registry + string.Join("/", package.Split('/').Select(Segment)) + "/latest";

            using (var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
            {
                limit.CancelAfter(RequestTimeout);
                try
                {
                    string text;
                    using (var client = http())
                    using (var request = new HttpRequestMessage(HttpMethod.Get, url))
                    {
                        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                        using (var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token).ConfigureAwait(false))
                        {
                            if (!response.IsSuccessStatusCode)
                                throw Unavailable(name, Loc.F("the server answered {0}", (int)response.StatusCode));
                            var final = response.RequestMessage?.RequestUri;
                            if (final != null && final.Scheme != Uri.UriSchemeHttps)
                                throw Unavailable(name, Loc.T("the answer is not valid"));
                            text = await ReadLimitedAsync(response.Content, limit.Token).ConfigureAwait(false);
                        }
                    }

                    if (text == null)
                        throw Unavailable(name, Loc.T("the answer is too large"));
                    var json = ParseObject(text);
                    var version = json?["version"];
                    if (version?.Type != JTokenType.String || !PlainVersionPattern.IsMatch((string)version))
                        throw Unavailable(name, Loc.T("the answer is not valid"));
                    return Parse((string)version);
                }
                catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
                {
                    throw Unavailable(name, Loc.F("no answer in {0} seconds", (int)RequestTimeout.TotalSeconds));
                }
                catch (HttpRequestException ex)
                {
                    throw Unavailable(name, ex.InnerException?.Message ?? ex.Message);
                }
            }
        }

        private static JObject ParseObject(string text)
        {
            try
            {
                return JToken.Parse(text) as JObject;
            }
            catch (JsonException)
            {
                return null;
            }
        }

        private static InvalidOperationException Unavailable(string name, string reason) =>
            new InvalidOperationException(Loc.F("Could not check for a newer version of {0}: {1}", name, reason));

        /// <summary>The answer as text, or null when it is longer than the limit.</summary>
        private static async Task<string> ReadLimitedAsync(HttpContent content, CancellationToken cancellation)
        {
            using (var stream = await content.ReadAsStreamAsync().ConfigureAwait(false))
            using (var buffer = new MemoryStream())
            {
                var chunk = new byte[8192];
                int read;
                while ((read = await stream.ReadAsync(chunk, 0, chunk.Length, cancellation).ConfigureAwait(false)) > 0)
                {
                    if (buffer.Length + read > MaxAnswerBytes)
                        return null;
                    buffer.Write(chunk, 0, read);
                }
                return new UTF8Encoding(false).GetString(buffer.ToArray());
            }
        }

        // ---- comparing versions ----

        /// <summary>
        /// Compares two semantic versions (major.minor.patch, an optional prerelease: a prerelease is older than the same release).
        /// Null when one of them is not a valid version.
        /// </summary>
        public static int? Compare(string left, string right)
        {
            var a = Parse(left);
            var b = Parse(right);
            return a == null || b == null ? (int?)null : Compare(a, b);
        }

        private static int Compare(SemVer a, SemVer b)
        {
            var numbers = new[] { a.Major.CompareTo(b.Major), a.Minor.CompareTo(b.Minor), a.Patch.CompareTo(b.Patch) }.FirstOrDefault(c => c != 0);
            if (numbers != 0)
                return numbers;
            if (a.Pre == null || b.Pre == null)
                return a.Pre == null ? (b.Pre == null ? 0 : 1) : -1;

            for (var i = 0; i < Math.Min(a.Pre.Length, b.Pre.Length); i++)
            {
                var x = a.Pre[i];
                var y = b.Pre[i];
                var xNumber = x.All(char.IsDigit);
                var yNumber = y.All(char.IsDigit);
                int order;
                if (xNumber && yNumber)
                    order = x.Length != y.Length ? x.Length.CompareTo(y.Length) : string.CompareOrdinal(x, y);
                else if (xNumber != yNumber)
                    order = xNumber ? -1 : 1; // numbers come before words
                else
                    order = string.CompareOrdinal(x, y);
                if (order != 0)
                    return order < 0 ? -1 : 1;
            }
            return a.Pre.Length.CompareTo(b.Pre.Length);
        }

        private static SemVer Parse(string text)
        {
            var match = VersionPattern.Match((text ?? "").Trim());
            if (!match.Success)
                return null;
            return new SemVer
            {
                Major = long.Parse(match.Groups[1].Value),
                Minor = long.Parse(match.Groups[2].Value),
                Patch = long.Parse(match.Groups[3].Value),
                Pre = match.Groups[4].Success ? match.Groups[4].Value.Split('.') : null,
            };
        }

        private sealed class SemVer
        {
            public long Major { get; set; }
            public long Minor { get; set; }
            public long Patch { get; set; }
            public string[] Pre { get; set; }

            public string Text => Major + "." + Minor + "." + Patch + (Pre == null ? "" : "-" + string.Join(".", Pre));
        }
    }
}
