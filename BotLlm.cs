// =====================================================================================
//  PlayerBots / BotLlm.cs
//
//  Talks to your local LLM (KoboldCpp) over HTTP.
//
//  THREADING (read this before editing!)
//  ModernUO runs ALL game logic on ONE thread. You must never touch a Mobile, Item,
//  Map, Timer or World from another thread. The rule used here:
//     1. On the game thread, copy everything the LLM needs into plain strings.
//     2. Send the HTTP request asynchronously (this runs off the game thread).
//     3. When the answer arrives, hop BACK onto the game thread with
//        Core.LoopContext.Post(...) and only then touch the bot.
//  Because of ConfigureAwait(false) on every await, the code between the request and
//  the Post() never touches game state. Keep it that way.
//
//  The endpoint used is OpenAI-compatible:  POST {LlmBaseUrl}/chat/completions
//  KoboldCpp supports this. Any other OpenAI-style server (llama.cpp server, Ollama's
//  /v1, LM Studio, ...) also works by changing BotConfig.LlmBaseUrl.
// =====================================================================================

using System;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Server.Logging;

namespace Server.PlayerBots;

public static class BotLlm
{
    private static readonly ILogger logger = LogFactory.GetLogger(typeof(BotLlm));

    private static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromSeconds(BotConfig.LlmTimeoutSeconds)
    };

    // Limits how many requests are in flight. This is a thread-boundary primitive, which
    // is the one place ModernUO's code standards allow it (it is not game state).
    private static readonly SemaphoreSlim Gate = new(BotConfig.LlmMaxConcurrent, BotConfig.LlmMaxConcurrent);

    /// <summary>
    /// Ask the LLM for one chat line. Call from the game thread.
    /// <paramref name="onReply"/> runs back on the game thread; it receives null if the
    /// request failed or timed out (so you can fall back to a canned line).
    /// </summary>
    public static void RequestReply(string systemPrompt, string userLine, Action<string> onReply)
    {
        if (!BotConfig.LlmEnabled)
        {
            onReply(null);
            return;
        }

        // Fire and forget. Exceptions are handled inside, so nothing is left unobserved.
        _ = RunAsync(systemPrompt, userLine, onReply);
    }

    private static async Task RunAsync(string systemPrompt, string userLine, Action<string> onReply)
    {
        string reply = null;

        // If every slot is busy, drop the request instead of queueing stale chatter.
        // (Players expect an answer within seconds, not minutes.)
        if (!await Gate.WaitAsync(0).ConfigureAwait(false))
        {
            Core.LoopContext.Post(() => onReply(null));
            return;
        }

        try
        {
            var body = JsonSerializer.Serialize(new
            {
                model = BotConfig.LlmModel,
                max_tokens = BotConfig.LlmMaxTokens,
                temperature = BotConfig.LlmTemperature,
                stop = new[] { "\n" },
                messages = new object[]
                {
                    new { role = "system", content = systemPrompt },
                    new { role = "user", content = userLine }
                }
            });

            using var content = new StringContent(body, Encoding.UTF8, "application/json");
            using var response = await Http.PostAsync($"{BotConfig.LlmBaseUrl}/chat/completions", content)
                .ConfigureAwait(false);

            response.EnsureSuccessStatusCode();

            var json = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);

            reply = doc.RootElement
                .GetProperty("choices")[0]
                .GetProperty("message")
                .GetProperty("content")
                .GetString();
        }
        catch (Exception ex)
        {
            logger.Warning("LLM request failed: {Message}", ex.Message);
        }
        finally
        {
            Gate.Release();
        }

        var cleaned = Clean(reply);

        // Back to the game thread. The callback MUST re-validate everything (is the bot
        // still alive? still near the speaker?) because the world moved on while we waited.
        Core.LoopContext.Post(() => onReply(cleaned));
    }

    /// <summary>Strip things that break the "I'm a UO player" illusion.</summary>
    private static string Clean(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        text = text.Trim().Trim('"');

        // UO overhead text is short; very long lines scroll off and look wrong.
        const int maxLen = 120;
        if (text.Length > maxLen)
        {
            text = text[..maxLen].TrimEnd();
        }

        return text.Length == 0 ? null : text;
    }
}
