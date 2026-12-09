using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using UnityEngine;

namespace LiveStock.Config
{
    /// <summary>
    /// 每局 Server 可調參數。依序套用：Inspector 預設值 → server_config.yml → 命令列（例如 <c>-npc.count 20</c>）。
    /// 檔案只需要寫想改的欄位；沒寫、寫 <c>default</c> 或 <c>~</c> 的欄位維持 Inspector 上的值。
    /// 只有 Server 端程式會讀取；需要給 Client 的值由 Server 透過 Fusion 同步下去。
    /// </summary>
    public static class ServerConfig
    {
        public const string FileName = "server_config.yml";
        const string Tag = "[ServerConfig]";

        static Dictionary<string, string> values;
        static readonly HashSet<string> warned = new(StringComparer.OrdinalIgnoreCase);
        static HashSet<string> known;

        /// <summary>實際讀到的設定檔路徑；沒有檔案時為 null。</summary>
        public static string SourcePath { get; private set; }

        /// <summary>預期的設定檔位置：Editor 為專案根目錄，Windows 打包後為 .exe 所在資料夾。</summary>
        public static string DefaultPath
        {
            get
            {
                try { return Path.Combine(Path.GetDirectoryName(Application.dataPath) ?? ".", FileName); }
                catch { return FileName; }
            }
        }

        /// <summary>所有合法的 key（取自 <see cref="ServerConfigKeys"/> 的常數）。</summary>
        public static IReadOnlyCollection<string> KnownKeys => Known;

        static HashSet<string> Known => known ??= new HashSet<string>(
            typeof(ServerConfigKeys).GetFields(BindingFlags.Public | BindingFlags.Static)
                .Where(f => f.IsLiteral && f.FieldType == typeof(string))
                .Select(f => (string)f.GetRawConstantValue()),
            StringComparer.OrdinalIgnoreCase);

        static Dictionary<string, string> Values
        {
            get
            {
                if (values == null) Load();
                return values;
            }
        }

        // 關閉 Domain Reload 時，每次進入 Play Mode 仍重新讀檔。
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetForPlayMode()
        {
            values = null;
            warned.Clear();
        }

        /// <summary>重新讀取設定檔與命令列。已生成的物件不會自動更新，下一次讀取時才生效。</summary>
        public static void Reload()
        {
            warned.Clear();
            Load();
        }

        static void Load()
        {
            values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            SourcePath = null;
            string path = ReadArg("-config");
            path = string.IsNullOrWhiteSpace(path) ? DefaultPath : Path.GetFullPath(path.Trim());
            try
            {
                if (File.Exists(path))
                {
                    Parse(File.ReadAllText(path, Encoding.UTF8), values, Path.GetFileName(path));
                    SourcePath = path;
                }
            }
            catch (Exception ex)
            {
                Debug.LogError($"{Tag} 無法讀取 {path}：{ex.Message}。本局全部使用 Inspector 預設值。");
                values.Clear();
            }

            ApplyCommandLine(values);

            foreach (var key in values.Keys.Where(k => !Known.Contains(k)).ToArray())
            {
                Debug.LogWarning($"{Tag} 不認得的參數「{key}」，已忽略（拼字錯誤？可用的 key 見 server_config.yml）。");
                values.Remove(key);
            }

            var active = values.Where(p => !IsUnset(p.Value)).OrderBy(p => p.Key, StringComparer.Ordinal).ToArray();
            var log = new StringBuilder();
            log.Append(Tag).Append(' ')
                .Append(SourcePath != null ? "讀取 " + SourcePath : "找不到 " + path + "，只套用命令列參數")
                .Append($"；覆寫 {active.Length} 項");
            foreach (var pair in active) log.Append("\n  ").Append(pair.Key).Append(" = ").Append(pair.Value);
            Debug.Log(log.ToString());
        }

        // ------------------------------------------------------------------ 讀值

        /// <summary>設定檔或命令列有指定這個 key（且不是 default）。</summary>
        public static bool Has(string key) => TryGetRaw(key, out _);

        public static bool TryGetRaw(string key, out string value)
        {
            if (Values.TryGetValue(key, out value) && !IsUnset(value)) return true;
            value = null;
            return false;
        }

        public static float Float(string key, float fallback, float min = float.NegativeInfinity, float max = float.PositiveInfinity)
        {
            if (!TryGetRaw(key, out var raw)) return fallback;
            if (!float.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out float v) || float.IsNaN(v) || float.IsInfinity(v))
            {
                WarnOnce(key, $"「{raw}」不是數字，改用預設值 {fallback.ToString(CultureInfo.InvariantCulture)}。");
                return fallback;
            }
            if (v < min || v > max)
            {
                float clamped = Mathf.Clamp(v, min, max);
                WarnOnce(key, $"{raw} 超出範圍 [{min.ToString(CultureInfo.InvariantCulture)}, {max.ToString(CultureInfo.InvariantCulture)}]，改為 {clamped.ToString(CultureInfo.InvariantCulture)}。");
                return clamped;
            }
            return v;
        }

        public static int Int(string key, int fallback, int min = int.MinValue, int max = int.MaxValue)
        {
            if (!TryGetRaw(key, out var raw)) return fallback;
            if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v))
            {
                WarnOnce(key, $"「{raw}」不是整數，改用預設值 {fallback}。");
                return fallback;
            }
            if (v < min || v > max)
            {
                int clamped = Mathf.Clamp(v, min, max);
                WarnOnce(key, $"{raw} 超出範圍 [{min}, {max}]，改為 {clamped}。");
                return clamped;
            }
            return v;
        }

        public static bool Bool(string key, bool fallback)
        {
            if (!TryGetRaw(key, out var raw)) return fallback;
            switch (raw.Trim().ToLowerInvariant())
            {
                case "true": case "yes": case "on": case "1": return true;
                case "false": case "no": case "off": case "0": return false;
            }
            WarnOnce(key, $"「{raw}」不是 true/false，改用預設值 {fallback}。");
            return fallback;
        }

        public static string String(string key, string fallback) => TryGetRaw(key, out var raw) ? raw : fallback;

        static void WarnOnce(string key, string message)
        {
            if (warned.Add(key)) Debug.LogWarning($"{Tag} {key}：{message}");
        }

        static bool IsUnset(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return true;
            string v = value.Trim();
            return v == "~" || v.Equals("null", StringComparison.OrdinalIgnoreCase)
                || v.Equals("default", StringComparison.OrdinalIgnoreCase);
        }

        // ------------------------------------------------------------------ 命令列

        static string ReadArg(string name)
        {
            var args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length - 1; i++)
                if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase)) return args[i + 1];
            return null;
        }

        /// <summary>接受 <c>-npc.count 20</c>、<c>--npc.count 20</c> 或 <c>-npc.count=20</c>。只處理含「.」的參數。</summary>
        static void ApplyCommandLine(IDictionary<string, string> into)
        {
            var args = Environment.GetCommandLineArgs();
            for (int i = 1; i < args.Length; i++)
            {
                string arg = args[i];
                if (arg.Length < 2 || arg[0] != '-') continue;
                string name = arg.TrimStart('-');
                string value = null;
                int eq = name.IndexOf('=');
                if (eq >= 0) { value = name.Substring(eq + 1); name = name.Substring(0, eq); }
                if (name.IndexOf('.') <= 0) continue;
                if (!Known.Contains(name))
                {
                    Debug.LogWarning($"{Tag} 命令列參數「{arg}」不是已知的 key，已忽略。");
                    continue;
                }
                if (value == null)
                {
                    if (i + 1 >= args.Length) { Debug.LogWarning($"{Tag} 命令列參數「{arg}」缺少數值。"); continue; }
                    value = args[++i];
                }
                into[name] = value.Trim();
            }
        }

        // ------------------------------------------------------------------ YAML 子集

        /// <summary>
        /// 解析 YAML 子集：以空白縮排的「區段: / key: value」、# 註解、單雙引號字串。
        /// 不支援清單、多行字串、錨點與 Tab 縮排。巢狀 key 攤平成「section.key」。
        /// </summary>
        public static void Parse(string text, IDictionary<string, string> into, string source = "yaml")
        {
            var stack = new List<(int indent, string key)>();
            var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            for (int n = 0; n < lines.Length; n++)
            {
                string line = StripComment(lines[n]).TrimEnd();
                if (n == 0 && line.Length > 0 && line[0] == '﻿') line = line.Substring(1);
                if (line.Trim().Length == 0) continue;
                string where = $"{source} 第 {n + 1} 行";

                int indent = 0;
                while (indent < line.Length && line[indent] == ' ') indent++;
                if (indent < line.Length && line[indent] == '\t')
                {
                    Debug.LogWarning($"{Tag} {where}：請用空白縮排，不要用 Tab，已略過。");
                    continue;
                }
                string body = line.Substring(indent);
                if (body == "---" || body == "...") continue;
                if (body.StartsWith("- ", StringComparison.Ordinal) || body == "-")
                {
                    Debug.LogWarning($"{Tag} {where}：不支援清單（- item），已略過。");
                    continue;
                }
                int colon = FindKeyColon(body);
                if (colon <= 0)
                {
                    Debug.LogWarning($"{Tag} {where}：看不懂「{body}」，格式應為 key: value。");
                    continue;
                }

                string key = Unquote(body.Substring(0, colon).Trim());
                string value = body.Substring(colon + 1).Trim();
                while (stack.Count > 0 && stack[stack.Count - 1].indent >= indent) stack.RemoveAt(stack.Count - 1);
                string full = stack.Count == 0 ? key : stack[stack.Count - 1].key + "." + key;
                if (value.Length == 0) stack.Add((indent, full));
                else into[full] = Unquote(value);
            }
        }

        static string StripComment(string line)
        {
            char quote = '\0';
            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];
                if (quote != '\0')
                {
                    if (c == quote) quote = '\0';
                    else if (c == '\\' && quote == '"') i++;
                }
                else if (c == '"' || c == '\'') quote = c;
                else if (c == '#' && (i == 0 || char.IsWhiteSpace(line[i - 1]))) return line.Substring(0, i);
            }
            return line;
        }

        static int FindKeyColon(string body)
        {
            char quote = '\0';
            for (int i = 0; i < body.Length; i++)
            {
                char c = body[i];
                if (quote != '\0') { if (c == quote) quote = '\0'; }
                else if (c == '"' || c == '\'') quote = c;
                else if (c == ':' && (i + 1 == body.Length || body[i + 1] == ' ')) return i;
            }
            return -1;
        }

        static string Unquote(string s)
        {
            if (s.Length >= 2 && ((s[0] == '"' && s[s.Length - 1] == '"') || (s[0] == '\'' && s[s.Length - 1] == '\'')))
            {
                string inner = s.Substring(1, s.Length - 2);
                return s[0] == '"' ? inner.Replace("\\\"", "\"").Replace("\\\\", "\\") : inner.Replace("''", "'");
            }
            return s;
        }
    }
}
