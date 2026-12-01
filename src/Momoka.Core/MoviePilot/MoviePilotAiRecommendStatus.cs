using System.Text.Json;

namespace Momoka.MoviePilot;

/// <summary>搜索结果 AI 推荐的轻量状态；保留服务端结果索引，不暴露 AI 响应原文。</summary>
public sealed record MoviePilotAiRecommendStatus(string State, IReadOnlyList<int> Results)
{
    public static MoviePilotAiRecommendStatus Parse(JsonElement data)
    {
        if (data.ValueKind != JsonValueKind.Object || !data.TryGetProperty("status", out var statusValue)
            || statusValue.ValueKind != JsonValueKind.String)
            throw new MoviePilotException("MoviePilot AI 推荐状态格式不正确，请重试");
        var state = statusValue.GetString();
        if (state is not ("disabled" or "idle" or "running" or "completed" or "error"))
            throw new MoviePilotException("MoviePilot AI 推荐状态无法识别，请重试");
        var results = new List<int>();
        if (data.TryGetProperty("results", out var resultValue))
        {
            if (resultValue.ValueKind != JsonValueKind.Array)
                throw new MoviePilotException("MoviePilot AI 推荐结果格式不正确，请重试");
            foreach (var item in resultValue.EnumerateArray())
            {
                if (!item.TryGetInt32(out var index) || index < 0 || index > 100_000)
                    throw new MoviePilotException("MoviePilot AI 推荐结果索引无效，请重新搜索");
                if (!results.Contains(index)) results.Add(index);
            }
        }
        return new(state!, results.AsReadOnly());
    }
}
