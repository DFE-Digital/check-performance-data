using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notifications;

// GOV.UK Notify renders Markdown inside personalisation values. The email body is deliberately
// Markdown — an administrator writes headings and links on purpose — but the values interpolated
// into it are not, and they come from content editors and, for a mailing-list name, from data paths
// that are not fully ours.
//
// The attack this prevents: a page title of "[Click here](http://evil.test)" arriving unescaped in
// an email sent from a gov.uk domain. Table-driven over every construct in Notify's subset, because
// a gap here is a phishing vector rather than a formatting bug.
public class NotifyMarkdownEscaperTests
{
    [Theory]
    // Links and images — the ones that actually matter.
    [InlineData("[Click here](http://evil.test)")]
    [InlineData("![img](http://evil.test/x.png)")]
    // Emphasis and code.
    [InlineData("*bold*")]
    [InlineData("_italic_")]
    [InlineData("`code`")]
    [InlineData("~~struck~~")]
    // Block constructs: a heading, a list, a blockquote, a rule.
    [InlineData("# Heading")]
    [InlineData("- item")]
    [InlineData("+ item")]
    [InlineData("1. item")]
    [InlineData("> quote")]
    [InlineData("---")]
    [InlineData("| a | b |")]
    // Notify's inset-text marker.
    [InlineData("^ inset text")]
    // An escape of an escape.
    [InlineData(@"\[not a link\]")]
    // Markup: "<" opens an HTML tag or an autolink in Markdown.
    [InlineData("<b>bold</b>")]
    [InlineData("<https://evil.test>")]
    public void EveryMarkdownConstruct_IsNeutralised(string hostile)
    {
        var escaped = NotifyMarkdownEscaper.Escape(hostile);

        // Every significant character is escaped by its own backslash, and so is every backslash.
        Assert.Null(FirstUnescapedSignificant(escaped));
    }

    // Walks the output as escape pairs: a backslash takes the next character with it. A significant
    // character met outside a pair, or a backslash with nothing to escape, is a hole. Looking back
    // one character instead would let an escaper that stopped escaping backslash itself pass.
    internal static string? FirstUnescapedSignificant(string escaped)
    {
        for (var i = 0; i < escaped.Length; i++)
        {
            if (escaped[i] == '\\')
            {
                if (i + 1 >= escaped.Length) return $"dangling backslash at {i} in \"{escaped}\"";
                i++;
                continue;
            }

            if (@"`*_{}[]()#+-.!|<>~^".Contains(escaped[i])) return $"'{escaped[i]}' at {i} in \"{escaped}\"";
        }

        return null;
    }

    [Fact]
    public void ABackslashInTheValue_IsItselfEscaped()
    {
        Assert.Equal(@"a\\b", NotifyMarkdownEscaper.Escape(@"a\b"));
        Assert.Null(FirstUnescapedSignificant(NotifyMarkdownEscaper.Escape(@"\[x\]")));
    }

    [Theory]
    [InlineData("http://3232235777/login")]
    [InlineData("HTTPS://evil")]
    [InlineData("ftp://host/x")]
    public void ASchemeSeparator_IsBroken_SoABareUrlIsNotAutoLinked(string url)
    {
        var escaped = NotifyMarkdownEscaper.Escape("See " + url);

        // The colon is escaped, so "://" never appears bare.
        Assert.False(System.Text.RegularExpressions.Regex.IsMatch(escaped, @"(?<!\\)://"), escaped);
        Assert.Contains(@"\://", escaped);
        Assert.Contains("See", escaped);
    }

    [Fact]
    public void AColonThatIsNotASchemeSeparator_IsLeftAlone()
    {
        Assert.Equal("Results: June", NotifyMarkdownEscaper.Escape("Results: June"));
    }

    // Every Unicode Format character is invisible in an email, and EmailLinkGuard refuses all of
    // them in a link; the escaper and the subject flattener drop them too. U+2028 and U+2029 are
    // line separators, not Format, and are flattened like a newline.
    [Theory]
    [InlineData('\u200B')]
    [InlineData('\u200C')]
    [InlineData('\u200D')]
    [InlineData('\u2060')]
    [InlineData('\uFEFF')]
    [InlineData('\u061C')]
    [InlineData('\u00AD')]
    [InlineData('\u202E')]
    [InlineData('\u2066')]
    public void InvisibleFormatCharacters_AreStripped(char invisible)
    {
        var value = $"pa{invisible}ge";

        Assert.Equal("page", NotifyMarkdownEscaper.Escape(value));
        Assert.Equal("page", NotifyMarkdownEscaper.Flatten(value));
    }

    [Theory]
    [InlineData('\u2028')]
    [InlineData('\u2029')]
    public void UnicodeLineSeparators_AreFlattenedToASpace(char separator)
    {
        Assert.Equal("one two", NotifyMarkdownEscaper.Escape($"one{separator}two"));
        Assert.Equal("one two", NotifyMarkdownEscaper.Flatten($"one{separator}two"));
    }

    [Fact]
    public void TheTextItselfSurvives_SoAnEscapedTitleIsStillReadable()
    {
        // Escaping must not mangle ordinary words — Notify strips the backslashes when it renders.
        var escaped = NotifyMarkdownEscaper.Escape("Key Stage 4 (June 2026) results");

        Assert.Contains("Key Stage 4", escaped);
        Assert.Contains("June 2026", escaped);
        Assert.Contains("results", escaped);
    }

    [Theory]
    [InlineData("first\nsecond")]
    [InlineData("first\r\nsecond")]
    [InlineData("first\rsecond")]
    public void LineBreaks_AreFlattened(string multiline)
    {
        // A newline inside an interpolated value can close the construct it sits in — turning one
        // bullet into several, or ending a blockquote early.
        var escaped = NotifyMarkdownEscaper.Escape(multiline);

        Assert.DoesNotContain('\n', escaped);
        Assert.DoesNotContain('\r', escaped);
        Assert.Equal("first second", escaped);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void NullAndEmpty_BecomeEmpty(string? value)
    {
        Assert.Equal(string.Empty, NotifyMarkdownEscaper.Escape(value));
    }

    [Fact]
    public void Escaping_IsNotIdempotent_ButRemainsSafeWhenAppliedTwice()
    {
        // Double-escaping shows backslashes to the reader, which is ugly rather than dangerous.
        // Pinned so nobody "fixes" it by making Escape skip already-escaped input, which would
        // reintroduce the injection for a value that legitimately contains a backslash.
        var once = NotifyMarkdownEscaper.Escape("[a](b)");
        var twice = NotifyMarkdownEscaper.Escape(once);

        Assert.NotEqual(once, twice);
        Assert.DoesNotContain("](", twice);
    }

    // ── Flatten (subject-line values) ───────────────────────────────────────

    [Fact]
    public void Flatten_LeavesMarkdownCharactersUnescaped()
    {
        // Notify renders no Markdown in a subject, so backslash-escaping would show up as literal
        // backslashes in an inbox.
        var flattened = NotifyMarkdownEscaper.Flatten("Key stage 4 (June 2026) results");

        Assert.Equal("Key stage 4 (June 2026) results", flattened);
    }

    [Fact]
    public void Flatten_RemovesControlCharactersAndCollapsesLineBreaks()
    {
        var flattened = NotifyMarkdownEscaper.Flatten("Line one\nLine\ttwo\r\nLine three");

        Assert.DoesNotContain('\n', flattened);
        Assert.DoesNotContain('\r', flattened);
        Assert.DoesNotContain('\t', flattened);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Flatten_NullAndEmpty_BecomeEmpty(string? value)
    {
        Assert.Equal(string.Empty, NotifyMarkdownEscaper.Flatten(value));
    }

    // Control characters and bidi marks are invisible but change what a reader sees: a right-to-left
    // override can make a link label read backwards, and a C1 control can hide text in some clients.
    // Written as escapes so the characters stay visible in source.
    [Theory]
    [InlineData("a\u0000b", "ab")]
    [InlineData("a\u0007b", "ab")]
    [InlineData("a\tb", "ab")]
    [InlineData("a\u007Fb", "ab")]
    [InlineData("a\u0085b", "ab")]
    [InlineData("a\u009Fb", "ab")]
    [InlineData("a\u202Eb", "ab")]
    [InlineData("a\u202Ab\u202Bc\u202Cd\u202De", "abcde")]
    [InlineData("a\u2066b\u2067c\u2068d\u2069e", "abcde")]
    [InlineData("a\u200Eb\u200Fc", "abc")]
    public void Escape_RemovesControlAndBidiCharacters(string value, string expected)
    {
        Assert.Equal(expected, NotifyMarkdownEscaper.Escape(value));
    }

    [Fact]
    public void Escape_StillFlattensLineBreaksToASpace()
    {
        Assert.Equal("one two", NotifyMarkdownEscaper.Escape("one\r\ntwo"));
    }

    [Theory]
    [InlineData("a\u202Eb", "ab")]
    [InlineData("a\u2066b\u2069c", "abc")]
    [InlineData("a\u200Eb\u200Fc", "abc")]
    public void Flatten_RemovesBidiCharacters(string value, string expected)
    {
        Assert.Equal(expected, NotifyMarkdownEscaper.Flatten(value));
    }

    // A hidden character inside "://" must not hide the scheme separator from the escape: it is
    // dropped, and what is left would otherwise be a live link.
    [Theory]
    [InlineData("https:​//evil.example", "https\\://evil\\.example")]
    [InlineData("https:/​/evil.example", "https\\://evil\\.example")]
    [InlineData("https:⁠­//evil.example", "https\\://evil\\.example")]
    public void Escape_StillEscapesASchemeSeparator_WhenAHiddenCharacterSplitsIt(string value, string expected)
    {
        Assert.Equal(expected, NotifyMarkdownEscaper.Escape(value));
    }

    // Tag characters (U+E0001, U+E0020 to U+E007F) and musical format characters (U+1D173 to U+1D17A)
    // are above U+FFFF, so each is two surrogate chars that no per-char category test can see.
    [Theory]
    [InlineData("a\U000E0041b", "ab")]
    [InlineData("a\U000E0001b", "ab")]
    [InlineData("a\U0001D173b", "ab")]
    public void EscapeAndFlatten_RemoveFormatCharactersAboveTheBasicPlane(string value, string expected)
    {
        Assert.Equal(expected, NotifyMarkdownEscaper.Escape(value));
        Assert.Equal(expected, NotifyMarkdownEscaper.Flatten(value));
    }

    [Fact]
    public void Escape_KeepsAVisibleCharacterAboveTheBasicPlane()
    {
        Assert.Equal("a\U0001F600b", NotifyMarkdownEscaper.Escape("a\U0001F600b"));
    }
}
