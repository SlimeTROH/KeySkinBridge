using System;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace KeySkin
{
    // When adding OsuSim to a previous Bridge export, avoid keeping a renderer
    // which boxes every visible note on every frame. Match template CODE only.
    // Skin paths, lane flags, width, key count and LN cut do not enter the hash.
    internal static class BridgeRendererUpgrade
    {
        // LF, UTF-8, no trailing newline, original substitution tokens restored.
        // Includes the intermediate release that introduced hold release handling.
        static readonly string[] LaneTemplates = {
            "484a68461a9c00301b03f26a7ce667d1c9b3f5f4d050c84b77942ce8bc19e929",
            "20de4a4ba5fa919da65bae58921ac0e62d4f630b084ac01ee8ea256c2b7a30b3",
            "1ef0b6a8086e569cf581567242f73f72f711174e0ec9c5b52f70f2d440a19488"
        };
        static readonly string[] HoldTemplates = {
            "ce81aa307fc24061291b3e08b9d4c23660611660c1aff072e55aaded762a0432",
            "deef61bc25437b80bb3034be5b1fb2688018c9df0370c7659c13813d7303b5bc"
        };
        static readonly string[] PoolTemplates = {
            "792b2a4a1673ac4c14ae27987f5b340ff465ac1e411899adc602ccc90a087c69",
            "864d2bf5f17729c99e3ddb735c19dfe8b46d4402cbeea52eeab2c00468711e0c"
        };

        static bool Known(string text, string[] fingerprints)
        {
            using (var sha=SHA256.Create())
            {
                var bytes=sha.ComputeHash(Encoding.UTF8.GetBytes(text));
                string hash=BitConverter.ToString(bytes).Replace("-","").ToLowerInvariant();
                return Array.IndexOf(fingerprints,hash)>=0;
            }
        }

        static string Template(string name) =>
            Skin.ReadScript(name+".lua").Replace("\r\n","\n").TrimEnd();

        // Blocks are emitted as do ... end with indented nested functions.
        static string Block(string script,string template,out int start)
        {
            string header=template.Substring(0,template.IndexOf('\n'));
            start=script.IndexOf(header,StringComparison.Ordinal);
            if (start<0 || start!=script.LastIndexOf(header,StringComparison.Ordinal)) return null;
            int last=script.IndexOf("\nend\n",start,StringComparison.Ordinal);
            return last<0 || last-start>131072 ? null : script.Substring(start,last+4-start);
        }

        internal static string Upgrade(string original, int keys)
        {
            if (keys<3 || keys>10 || !original.Contains("local legacyBodies = {}") ||
                !original.Contains("local straight = true") || !original.Contains("notePool={}"))
                return original;
            // The projected and tiled renderers use different shared state.
            // Upgrade only compatible flat layouts and keep the three modules in sync.
            string s=original.Replace("\r\n","\n");
            string lane=Template("LanePaths"),hold=Template("HoldQuads"),pool=Template("NoteBehavior");
            string a=Block(s,lane,out int i),b=Block(s,hold,out int j),c=Block(s,pool,out int k);
            if (a==null || b==null || c==null || i+a.Length>=j || j+b.Length>=k ||
                !string.IsNullOrWhiteSpace(s.Substring(i+a.Length,j-i-a.Length)) ||
                !string.IsNullOrWhiteSpace(s.Substring(j+b.Length,k-j-b.Length))) return original;

            var geometry=Regex.Match(a,@"(?m)^    local paths=\{([0-9Ee.,+\-{} ]+)\}\n    local plane=false\n    local sourceWidth,sourceHeight=([0-9.]+),720\n    local lnCutPx=([0-9.]+)$");
            var rules=Regex.Match(b,@"(?m)^    local rules=\{([0-9Ee.,+\-{}\[\]= ]+)\}$");
            var flags=Regex.Match(c,@"(?m)^    local lanes=\{([a-zA-Z0-9.,+\-{}\[\]= ]*)\}$");
            if (!geometry.Success || !rules.Success || !flags.Success) return original;
            string key=keys.ToString(CultureInfo.InvariantCulture);
            string normalized=a.Replace(geometry.Value,
                "    local paths={GEOMETRY_PATHS}\n    local plane=SOURCE_PLANE\n    local sourceWidth,sourceHeight=SOURCE_WIDTH,720\n    local lnCutPx=LN_CUT_PX");
            if (!Known(normalized,LaneTemplates) ||
                !Known(b.Replace(rules.Value,"    local rules={STRETCHED_HOLDS}")
                    .Replace("note.anchorMin.x*"+key+"+.5","note.anchorMin.x*KEYCOUNT+.5"),HoldTemplates) ||
                !Known(c.Replace(flags.Value,"    local lanes={NOTE_BEHAVIOR}")
                    .Replace("    local keys="+key+"\n","    local keys=KEYCOUNT\n"),PoolTemplates))
                return original;

            string modules=lane.Replace("GEOMETRY_PATHS",geometry.Groups[1].Value)
                .Replace("SOURCE_PLANE","false").Replace("SOURCE_WIDTH",geometry.Groups[2].Value)
                .Replace("LN_CUT_PX",geometry.Groups[3].Value)+"\n\n"+
                hold.Replace("STRETCHED_HOLDS",rules.Groups[1].Value).Replace("KEYCOUNT",key)+"\n\n"+
                pool.Replace("KEYCOUNT",key).Replace("NOTE_BEHAVIOR",flags.Groups[1].Value);
            string result=s.Substring(0,i)+modules+s.Substring(k+c.Length);
            return original.Contains("\r\n") ? result.Replace("\n","\r\n") : result;
        }
    }
}
