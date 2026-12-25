using System;
using System.Diagnostics;
using System.IO;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace PcLink
{
    internal sealed partial class Session
    {
        const string TermsVersion="2026-12-25.v1";
        string TermsPath {get{return Path.Combine(Folder,"privacy-consent.txt");}}
        internal bool TermsAccepted {
            get { try { return File.Exists(TermsPath) && File.ReadAllText(TermsPath)==TermsVersion; }
                  catch { return false; } }
        }
        internal void AcceptTerms(){
            try { File.WriteAllText(TermsPath,TermsVersion); }
            catch { throw new InvalidOperationException("无法保存条款选择，请检查本地数据目录。"); }
        }
        // Account-specific, opt-in. The endpoint rechecks consent on every batch.
        internal bool ShareTargets {
            get { return Me != null && Me.share_targets; }
            set {
                if (Me == null || Connected) throw new InvalidOperationException("请先断开连接。");
                Me.share_targets = value;
                localConsent = value;
            }
        }
        bool? localConsent;
        readonly HashSet<string> shared = new HashSet<string>(StringComparer.Ordinal);
        bool sendingTargets;

        // Parse only a proxied connection line. Ignore IPs, paths, headers and direct routes.
        static readonly Regex targetLog = new Regex(
            @"\baccepted (?:tcp:|udp:|//|https?://)(?<target>[A-Za-z0-9.-]{3,253}:[0-9]{1,5})(?:/[^ ]*)? \[(?:http|socks) (?:->|>>) proxy\]",
            RegexOptions.CultureInvariant);
        internal static string ParseTarget(string line) {
            if (String.IsNullOrEmpty(line) || line.Length>2048) return null;
            var match=targetLog.Match(line);
            if(!match.Success) return null;
            string target=match.Groups["target"].Value.ToLowerInvariant();
            string host=target.Split(':')[0];
            return host.IndexOf('.')>0 && Uri.CheckHostName(host)==UriHostNameType.Dns
                && !host.EndsWith(".internal") && !host.EndsWith(".invalid") && !host.EndsWith(".local") && !host.EndsWith(".localhost")
                && host!=Deployment.Host && host!="api.ipify.org" ? target : null;
        }
        void OnTarget(object sender, DataReceivedEventArgs e) {
            var target=ParseTarget(e.Data);
            if(target==null) return;
            lock(gate) if(sender==core && shared.Count<24) shared.Add(target);
        }
        async Task FlushTargets() {
            if(!ShareTargets || sendingTargets || !Connected) return;
            string[] snapshot;
            lock(gate) {
                if (shared.Count==0) return;
                snapshot=new string[shared.Count];
                shared.CopyTo(snapshot);
                shared.Clear();
            }
            sendingTargets=true;
            try { await Send("targets",new {targets=snapshot},true); }
            catch { /* Optional diagnostics must not disturb the connection. */ }
            finally { sendingTargets=false; }
        }
    }
}
