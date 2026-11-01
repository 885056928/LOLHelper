using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LCU_API;

/// <summary>遍历海克斯页面已下发的RSC JSON，供全局榜与英雄推荐共用；不执行页面脚本。</summary>
internal static class MayhemPageJson
{
    internal static void Visit(string html, Action<JsonElement> visitor)
    {
        var stream = new StringBuilder();
        foreach (Match script in Regex.Matches(html, @"<script\b[^>]*>(.*?)</script>", RegexOptions.Singleline | RegexOptions.IgnoreCase, TimeSpan.FromSeconds(2)))
        {
            var push = Regex.Match(script.Groups[1].Value.Trim(), @"^self\.__next_f\.push\((.*)\);?$", RegexOptions.Singleline, TimeSpan.FromSeconds(2));
            if (!push.Success) continue;
            using var document = JsonDocument.Parse(push.Groups[1].Value);
            var data = document.RootElement;
            if (data.ValueKind == JsonValueKind.Array && data.GetArrayLength() == 2 && data[0].ValueKind == JsonValueKind.Number &&
                data[0].GetInt32() == 1 && data[1].ValueKind == JsonValueKind.String) stream.Append(data[1].GetString());
        }
        void Walk(JsonElement node, int depth)
        {
            if (depth > 48) throw new JsonException("海克斯页面嵌套层次异常。");
            visitor(node);
            if (node.ValueKind == JsonValueKind.Object)
            {
                foreach (var property in node.EnumerateObject()) Walk(property.Value, depth + 1);
            }
            else if (node.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in node.EnumerateArray()) Walk(item, depth + 1);
            }
            else if (node.ValueKind == JsonValueKind.String)
            {
                var text = node.GetString()!.TrimStart();
                if (!text.StartsWith('{') && !text.StartsWith('[')) return;
                JsonDocument nested;
                try
                {
                    nested = JsonDocument.Parse(text);
                }
                catch (JsonException)
                {
                    // 普通React文本也可能以括号开头，不能把非JSON文本当作数据目录。
                    return;
                }
                using (nested) Walk(nested.RootElement, depth + 1);
            }
        }
        foreach (var line in stream.ToString().Split('\n'))
        {
            var colon = line.IndexOf(':');
            if (colon < 0) continue;
            JsonDocument record;
            try
            {
                record = JsonDocument.Parse(line[(colon + 1)..]);
            }
            catch (JsonException)
            {
                // RSC资源引用和长度前缀文本不是JSON记录。
                continue;
            }
            using (record) Walk(record.RootElement, 0);
        }
    }
}
