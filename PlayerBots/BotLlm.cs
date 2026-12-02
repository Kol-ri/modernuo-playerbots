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
//
//  BACK-OFF: a failed request stops all requests for BotConfig.LlmBackoffSeconds, so a
//  shard without an LLM server (or with one that is down) gets canned lines and one
//  warning per back-off instead of a warning for every line a player says. The back-off
//  state is only read and written on the game thread: the async part just reports the
//  error back through the same Post() as the reply.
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

    // Game thread only. _backoffUntil is a Core.TickCount deadline, meaningful only while
    // _backingOff is set (compare by subtraction: tick counts can wrap).
    private static bool _backingOff;
    private static long _backoffUntil;
    private static bool _failedSinceLastReply;

    /// <summary>Seconds left in the current back-off; 0 when requests are being sent.</summary>
    public static int BackoffSecondsLeft =>
        _backingOff && Core.TickCount - _backoffUntil < 0 ? (int)((_backoffUntil - Core.TickCount + 999) / 1000) : 0;

    /// <summary>Ends a back-off now, e.g. after the LLM server has been started.</summary>
    public static void ResetBackoff() => _backingOff = false;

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

        if (_backingOff)
        {
            if (Core.TickCount - _backoffUntil < 0)
            {
                onReply(null);
                return;
            }

            _backingOff = false;
        }

        // Fire and forget. Exceptions are handled inside, so nothing is left unobserved.
        _ = RunAsync(systemPrompt, userLine, onReply);
    }

    private static async Task RunAsync(string systemPrompt, string userLine, Action<string> onReply)
    {
        string reply = null;
        string error = null;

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
            error = ex.Message;
        }
        finally
        {
            Gate.Release();
        }

        var cleaned = Clean(reply);

        // Back to the game thread. The callback MUST re-validate everything (is the bot
        // still alive? still near the speaker?) because the world moved on while we waited.
        Core.LoopContext.Post(() =>
        {
            if (error != null)
            {
                OnRequestFailed(error);
            }
            else if (_failedSinceLastReply)
            {
                _failedSinceLastReply = false;
                logger.Information("LLM chat is answering again");
            }

            onReply(cleaned);
        });
    }

    /// <summary>Game thread. Starts a back-off, unless one is already running (requests that
    /// were in flight when it started fail too, and must not log again).</summary>
    private static void OnRequestFailed(string error)
    {
        _failedSinceLastReply = true;

        if (BotConfig.LlmBackoffSeconds <= 0)
        {
            logger.Warning("LLM request failed: {Message}", error);
            return;
        }

        if (_backingOff && Core.TickCount - _backoffUntil < 0)
        {
            return;
        }

        _backingOff = true;
        _backoffUntil = Core.TickCount + BotConfig.LlmBackoffSeconds * 1000L;

        logger.Warning(
            "LLM request failed: {Message}. Bots use canned lines for {Seconds} s, then try again.",
            error,
            BotConfig.LlmBackoffSeconds
        );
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
