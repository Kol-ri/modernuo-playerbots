// =====================================================================================
//  PlayerBots / BotChat.cs
//
//  Text checks for bot chat: is a bot named in a line, does a line contain a word or
//  phrase, and what kind of line is it (greeting, thanks, ...). Pure string work with no
//  allocations and no game state, so it is safe from any thread (BotLlm uses it off the
//  game loop).
// =====================================================================================

using System;

namespace Server.PlayerBots;

/// <summary>What a heard line is about, for picking a canned reply.</summary>
public enum ChatTopic
{
    General,
    Greeting,
    Thanks,
    Farewell,
    Trade,
    Question,
}

public static class BotChat
{
    private static readonly string[] GreetingWords =
        { "hi", "hello", "hail", "hey", "greetings", "gm", "good morning", "good evening" };

    private static readonly string[] ThanksWords = { "thanks", "thank", "ty", "thx" };

    private static readonly string[] FarewellWords = { "bye", "farewell", "cya", "later", "gn" };

    private static readonly string[] TradeWords = { "wts", "wtb", "buy", "sell", "selling", "buying", "price", "gold" };

    /// <summary>
    /// True if <paramref name="botName"/>, or its first name (up to the first space), is in
    /// <paramref name="text"/> as a whole word: "thanks" does not name Hank, and "Bob" names
    /// "Bob Ironhand". Case-insensitive.
    /// </summary>
    public static bool IsNamed(string text, string botName)
    {
        if (string.IsNullOrEmpty(text) || string.IsNullOrWhiteSpace(botName))
        {
            return false;
        }

        var name = botName.AsSpan().Trim();

        if (ContainsWord(text, name))
        {
            return true;
        }

        var space = name.IndexOf(' ');
        return space > 0 && ContainsWord(text, name[..space]);
    }

    /// <summary>
    /// True if <paramref name="word"/> (a word or a phrase) occurs in <paramref name="text"/>
    /// with no letter or digit directly before or after it. Case-insensitive.
    /// </summary>
    public static bool ContainsWord(ReadOnlySpan<char> text, ReadOnlySpan<char> word)
    {
        if (word.IsEmpty || text.Length < word.Length)
        {
            return false;
        }

        var offset = 0;

        while (offset <= text.Length - word.Length)
        {
            var index = text[offset..].IndexOf(word, StringComparison.OrdinalIgnoreCase);

            if (index < 0)
            {
                return false;
            }

            var start = offset + index;
            var end = start + word.Length;

            if ((start == 0 || !char.IsLetterOrDigit(text[start - 1])) &&
                (end == text.Length || !char.IsLetterOrDigit(text[end])))
            {
                return true;
            }

            offset = start + 1;
        }

        return false;
    }

    /// <summary>True if any of <paramref name="words"/> is in <paramref name="text"/> as a whole word or phrase.</summary>
    public static bool ContainsAnyWord(ReadOnlySpan<char> text, string[] words)
    {
        for (var i = 0; i < words.Length; i++)
        {
            if (ContainsWord(text, words[i]))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The kind of line <paramref name="text"/> is, checked in this order: greeting, thanks, farewell, trade, question.</summary>
    public static ChatTopic Classify(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return ChatTopic.General;
        }

        if (ContainsAnyWord(text, GreetingWords))
        {
            return ChatTopic.Greeting;
        }

        if (ContainsAnyWord(text, ThanksWords))
        {
            return ChatTopic.Thanks;
        }

        if (ContainsAnyWord(text, FarewellWords))
        {
            return ChatTopic.Farewell;
        }

        if (ContainsAnyWord(text, TradeWords))
        {
            return ChatTopic.Trade;
        }

        return text.AsSpan().TrimEnd().EndsWith("?") ? ChatTopic.Question : ChatTopic.General;
    }

    /// <summary>True if two lines are the same, ignoring case, spaces and end punctuation.</summary>
    public static bool SameLine(string a, string b) =>
        a != null && b != null &&
        a.AsSpan().Trim().TrimEnd(".!? ").Equals(b.AsSpan().Trim().TrimEnd(".!? "), StringComparison.OrdinalIgnoreCase);
}
