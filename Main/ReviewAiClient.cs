using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace Main;

internal sealed record ReviewComment(string Fact, string Advice);

internal static class ReviewAiClient
{
    /// <summary>仅接收已展示的事实清单，与本地客户端和战绩服务的连接完全分离。</summary>
    internal static async Task<IReadOnlyList<ReviewComment>> GenerateAsync(string address, string model, string key,
        IReadOnlyList<string> facts, CancellationToken token, HttpMessageHandler? handler = null)
    {
        token.ThrowIfCancellationRequested();
        if (!Uri.TryCreate(address.Trim(), UriKind.Absolute, out var endpoint) ||
            endpoint.UserInfo.Length > 0 || endpoint.Query.Length > 0 || endpoint.Fragment.Length > 0 ||
            !(endpoint.Scheme == "https" || endpoint.Scheme == "http" && endpoint.IsLoopback))
        {
            throw new ArgumentException("请输入 HTTPS 服务地址，本机服务也可使用 HTTP。地址中请勿包含密钥或查询参数。");
        }
        if (string.IsNullOrWhiteSpace(model) || facts.Count == 0)
        {
            throw new ArgumentException("请填写模型名称并确认已有可用的复盘事实。");
        }
        var url = endpoint.AbsoluteUri.TrimEnd('/');
        if (!url.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase))
        {
            url += "/chat/completions";
        }
        using var client = new HttpClient(handler ?? new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        {
            Timeout = TimeSpan.FromSeconds(90), MaxResponseContentBufferSize = 512 * 1024
        };
        const string prompt = """
            你是英雄联盟复盘教练。以下数据只描述本局，聚焦当前所选英雄。选出最有训练价值的事实，给出中文分析和下次可执行的建议。
            仅输出 JSON 对象 {"reviews":[{"fact":1,"advice":"点评与建议"}]}，最多四条，每条引用不同的事实序号。
            advice 最多一百六十字，不复述数字、时间、英雄名或比分，这些由程序显示。不能编造原因、队友行为、位置和缺失的记录。
            把推测写成回看时应核实的问题，避免归咎玩家。只返回 JSON，不使用 Markdown。
            """;
        var input = new
        {
            model = model.Trim(),
            messages = new[]
            {
                new { role = "system", content = prompt },
                new { role = "user", content = string.Join("\n", facts.Select((fact, index) => $"{index + 1}. {fact}")) }
            },
            stream = false
        };
        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(input) };
        if (!string.IsNullOrWhiteSpace(key))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key.Trim());
        }
        using var response = await client.SendAsync(request, token);
        if (!response.IsSuccessStatusCode)
        {
            // 错误正文有可能回显认证参数，界面只给出状态码。
            throw new InvalidDataException($"模型服务返回 HTTP {(int)response.StatusCode}，请核对服务地址、密钥和模型权限。");
        }
        using var envelope = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
        var content = envelope.RootElement.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString()?.Trim() ?? "";
        var newline = content.IndexOf('\n');
        if (content.StartsWith("```") && content.EndsWith("```") && newline > 0 && newline < content.Length - 3)
        {
            content = content[(newline + 1)..^3];
        }
        using var result = JsonDocument.Parse(content);
        var items = new List<ReviewComment>();
        var used = new HashSet<int>();
        foreach (var row in result.RootElement.GetProperty("reviews").EnumerateArray())
        {
            // 时间和数值只从原始事实回填，拒绝越界引用、重复引用及模型自行补写的数字。
            if (row.ValueKind != JsonValueKind.Object || !row.TryGetProperty("fact", out var fact) ||
                fact.ValueKind != JsonValueKind.Number || !fact.TryGetInt32(out var index) || index < 1 || index > facts.Count ||
                !row.TryGetProperty("advice", out var text) || text.ValueKind != JsonValueKind.String)
            {
                continue;
            }
            var advice = text.GetString()!.Trim();
            if (advice.Length is 0 or > 160 || advice.Any(char.IsDigit) || !used.Add(index))
            {
                continue;
            }
            items.Add(new ReviewComment(facts[index - 1], advice));
            if (items.Count == 4)
            {
                break;
            }
        }
        if (items.Count == 0)
        {
            throw new InvalidDataException("模型回复没有可核对的有效点评，已保留本地分析。");
        }
        return items;
    }
}
