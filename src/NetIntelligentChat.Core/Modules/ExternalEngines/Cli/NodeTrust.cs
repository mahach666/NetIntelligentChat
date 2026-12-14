using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Localization;
using NetIntelligentChat.Core.Rpc;
using NetIntelligentChat.Core.Settings;

namespace NetIntelligentChat.Core.Acp
{
    /// <summary>What the Node.js that runs a program says when it opens a few secure connections itself, with the program's environment.</summary>
    public sealed class NodeTrustReport
    {
        public string Version { get; set; }

        /// <summary>true: this Node.js can list the certificates (22.15 and newer), so <see cref="SystemExtra"/> and <see cref="UsedExtra"/> mean something.</summary>
        public bool Known { get; set; }

        /// <summary>Certificates the system store trusts that the Node.js bundle does not.</summary>
        public int SystemExtra { get; set; }

        /// <summary>How many of them Node.js uses with the environment the program will get (more than zero: it looks into the system store).</summary>
        public int UsedExtra { get; set; }

        /// <summary>Test connections made.</summary>
        public int Attempts { get; set; }

        /// <summary>Test connections that failed the certificate check (not the network: a refused or timed-out connection says nothing about certificates).</summary>
        public int CertificateFailures { get; set; }

        /// <summary>Some connections failed the certificate check: an antivirus or a proxy replaces the certificates.</summary>
        public bool AtRisk => CertificateFailures > 0;

        /// <summary>Node.js already looks into the Windows store, so a failure means the root of the proxy is not there.</summary>
        public bool UsesSystemStore => Known && UsedExtra > 0;
    }

    /// <summary>
    /// Node.js (which runs the npm-based programs: Qwen Code, Gemini CLI, Copilot, ...) trusts its own bundle of certificate authorities and ignores the
    /// Windows store, unless NODE_USE_SYSTEM_CA=1 (Node.js 22.19+, 24+) or the flag --use-system-ca (22.15+) is given. Where an antivirus or a company proxy
    /// replaces the certificates of secure connections, the program then fails with "SELF_SIGNED_CERT_IN_CHAIN". The failure is random when only some
    /// connections are replaced (seen with Kaspersky: about two of three), so a one-message test usually passes while a longer conversation fails.
    /// This class asks the Node.js that will run the program, with the program's environment, to open several secure connections at once (the handshake
    /// only, no data) to the npm registry and counts the ones that fail the certificate check, so the check does not depend on luck.
    /// </summary>
    public static class NodeTrust
    {
        public const string SystemCaVariable = "NODE_USE_SYSTEM_CA";

        /// <summary>The host the test connections go to: the registry the chat's own Install button uses, so it is reachable wherever the programs can be installed.</summary>
        public const string TestHost = "registry.npmjs.org";

        private const string Attempts = "6";

        // Only single quotes inside: the script is one argument of the command line. Six handshakes at once (a replaced certificate hits only some of them),
        // each ends at once after the certificate check; "n" counts the answers, "f" the certificate failures.
        private const string Script =
            "const t=require('tls');const o={v:process.versions.node,n:0,f:0};" +
            "try{const b=new Set(t.rootCertificates);const s=t.getCACertificates('system').filter(c=>!b.has(c));const d=new Set(t.getCACertificates('default'));o.s=s.length;o.u=s.filter(c=>d.has(c)).length}catch(e){}" +
            "let left=" + Attempts + ";" +
            "const end=(code)=>{o.n++;if(/CERT|SELF_SIGNED|UNABLE_TO_VERIFY|UNABLE_TO_GET_ISSUER/.test(code||''))o.f++;if(--left===0)console.log(JSON.stringify(o))};" +
            "for(let i=0;i<" + Attempts + ";i++){let fin=false;const once=(c)=>{if(!fin){fin=true;end(c)}};" +
            "const x=t.connect({host:'" + TestHost + "',port:443,servername:'" + TestHost + "'},()=>{once('');x.destroy()});" +
            "x.on('error',e=>once(e&&e.code));x.setTimeout(4000,()=>{once('TIMEOUT');x.destroy()})}";

        /// <summary>Runs <c>node</c> with the launch's environment and reads what it says. Null when Node.js is not found or does not answer.</summary>
        public static NodeTrustReport Inspect(EngineLaunch launch, string pathVariable, TimeSpan timeout)
        {
            var node = EngineLocator.FindByNames(new[] { "node.exe", "node" }, null, pathVariable, null);
            if (node == null)
                return null;
            try
            {
                var info = new ProcessStartInfo
                {
                    FileName = node,
                    Arguments = ArgumentQuoting.Join(new[] { "-e", Script }),
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    RedirectStandardInput = true,
                };
                EngineProcess.ApplyEnvironment(info, launch.Environment);
                using (var process = Process.Start(info))
                {
                    process.StandardInput.Close();
                    var output = process.StandardOutput.ReadToEndAsync();
                    process.StandardError.ReadToEndAsync();
                    if (!process.WaitForExit((int)timeout.TotalMilliseconds))
                    {
                        try
                        {
                            process.Kill();
                        }
                        catch (InvalidOperationException)
                        {
                        }
                        return null;
                    }
                    return Parse(output.GetAwaiter().GetResult());
                }
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception || ex is IOException || ex is InvalidOperationException)
            {
                return null;
            }
        }

        /// <summary>Reads the line the script prints. Null when there is no usable answer.</summary>
        public static NodeTrustReport Parse(string output)
        {
            var line = (output ?? "").Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.StartsWith("{", StringComparison.Ordinal));
            if (line == null)
                return null;
            try
            {
                var json = JObject.Parse(line);
                var version = (string)json["v"];
                if (string.IsNullOrEmpty(version))
                    return null;
                var known = json["s"] != null && json["u"] != null;
                return new NodeTrustReport
                {
                    Version = version,
                    Known = known,
                    SystemExtra = known ? (int)json["s"] : 0,
                    UsedExtra = known ? (int)json["u"] : 0,
                    Attempts = json["n"] != null ? (int)json["n"] : 0,
                    CertificateFailures = json["f"] != null ? (int)json["f"] : 0,
                };
            }
            catch (Exception ex) when (ex is Newtonsoft.Json.JsonException || ex is InvalidCastException || ex is FormatException)
            {
                return null;
            }
        }

        /// <summary>The warning for the settings window when the program's Node.js fails the certificate check of secure connections here; empty when all is well.</summary>
        public static string Warning(NodeTrustReport report)
        {
            if (report == null || !report.AtRisk)
                return "";
            var failed = report.CertificateFailures.ToString(CultureInfo.InvariantCulture);
            var total = Math.Max(report.Attempts, report.CertificateFailures).ToString(CultureInfo.InvariantCulture);
            return report.UsesSystemStore
                ? Loc.F("{0} of {1} test connections to registry.npmjs.org fail the certificate check in the Node.js of this program (version {2}), although it uses the Windows certificate store. The root certificate of the antivirus or the company proxy is probably not in that store: add NODE_EXTRA_CA_CERTS (the path to the root certificate in PEM format) to the environment variables of this program.", failed, total, report.Version)
                : Loc.F("{0} of {1} test connections to registry.npmjs.org fail the certificate check in the Node.js of this program (version {2}). An antivirus or a company proxy replaces the certificates and installs its own root in Windows, which this Node.js ignores. The program can then fail at random with “self-signed certificate in certificate chain”, and a short test may pass. Update Node.js to version 22.19 or newer (24 is fine), or add NODE_EXTRA_CA_CERTS (the path to the root certificate in PEM format) to the environment variables of this program.", failed, total, report.Version);
        }
    }
}
