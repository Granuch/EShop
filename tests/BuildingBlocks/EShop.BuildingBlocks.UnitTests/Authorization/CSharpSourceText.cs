namespace EShop.BuildingBlocks.UnitTests.Authorization;

/// <summary>
/// A C# file split into what the compiler sees as code and what it sees as string content, so that
/// <see cref="RoleCheckScanner"/> can search each without being fooled by the other: a role check described in a comment
/// is not a check, and <c>"https://…"</c> does not start a comment.
///
/// <para>
/// It understands comments, preprocessor directives, character literals, and regular, verbatim, interpolated and raw
/// strings. The holes of an interpolated string are code. Input it cannot follow throws instead of being skipped, so a
/// file is never silently left unscanned.
/// </para>
/// </summary>
internal sealed class CSharpSourceText
{
    /// <summary>A string literal: where its opening quote is, and its content with any interpolation holes removed.</summary>
    internal readonly record struct Literal(int Start, string Value);

    private readonly string _source;
    private readonly char[] _code;
    private readonly char[] _withoutComments;
    private readonly List<Literal> _literals = [];
    private int _position;

    public CSharpSourceText(string source)
    {
        _source = source.Replace("\r\n", "\n");
        _code = _source.ToCharArray();
        _withoutComments = _source.ToCharArray();

        ReadCode(insideHole: false);

        Code = new string(_code);
        WithoutComments = new string(_withoutComments);
    }

    /// <summary>The source with comments, directives and string contents blanked. Offsets match the original.</summary>
    public string Code { get; }

    /// <summary>The source with only comments and directives blanked: what a reader of the check should be shown.</summary>
    public string WithoutComments { get; }

    public IReadOnlyList<Literal> Literals => _literals;

    /// <summary>The one-based line of <paramref name="offset"/>.</summary>
    public int LineOf(int offset) => _source.AsSpan(0, offset).Count('\n') + 1;

    /// <summary>The line holding <paramref name="offset"/>, without comments and with whitespace collapsed.</summary>
    public string LineText(int offset)
    {
        var start = offset == 0 ? 0 : WithoutComments.LastIndexOf('\n', offset - 1) + 1;
        var end = WithoutComments.IndexOf('\n', offset);
        var line = WithoutComments[start..(end < 0 ? WithoutComments.Length : end)];

        return string.Join(' ', line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    private char Peek(int ahead = 0)
        => _position + ahead < _source.Length ? _source[_position + ahead] : '\0';

    private bool AtEnd => _position >= _source.Length;

    /// <summary>Reads code to the end of the file, or to the end of an interpolation hole.</summary>
    private void ReadCode(bool insideHole)
    {
        var depth = 0;

        while (!AtEnd)
        {
            var current = Peek();

            if (current == '/' && Peek(1) == '/')
            {
                BlankComment(EndOfLine());
            }
            else if (current == '/' && Peek(1) == '*')
            {
                var close = _source.IndexOf("*/", _position + 2, StringComparison.Ordinal);
                BlankComment(close < 0 ? throw Unreadable("a comment is never closed") : close + 2);
            }
            else if (current == '#' && !insideHole && IsFirstOnLine())
            {
                BlankComment(EndOfLine());
            }
            else if (current == '\'')
            {
                ReadCharacter();
            }
            else if (StartsString(out var dollars, out var verbatim, out var prefix))
            {
                ReadString(dollars, verbatim, prefix);
            }
            else if (insideHole && depth == 0 && current == '}')
            {
                return;
            }
            else if (insideHole && depth == 0 && current == ':' && Peek(1) != ':' && Peek(-1) != ':')
            {
                // A format specifier: text up to the end of the hole, not code.
                while (!AtEnd && Peek() != '}')
                {
                    BlankInCode();
                }
            }
            else
            {
                depth += current switch { '(' or '[' or '{' => 1, ')' or ']' or '}' => -1, _ => 0 };
                _position++;
            }
        }

        if (insideHole)
        {
            throw Unreadable("an interpolation hole is never closed");
        }
    }

    private bool StartsString(out int dollars, out bool verbatim, out int prefix)
    {
        dollars = 0;
        verbatim = false;
        prefix = 0;

        while (Peek(prefix) is '$' or '@')
        {
            if (Peek(prefix) == '$')
            {
                dollars++;
            }
            else
            {
                verbatim = true;
            }

            prefix++;
        }

        return Peek(prefix) == '"';
    }

    private void ReadString(int dollars, bool verbatim, int prefix)
    {
        var start = _position;
        _position += prefix;

        var quotes = RunOf('"');
        var value = new System.Text.StringBuilder();

        if (!verbatim && quotes >= 3)
        {
            _position += quotes;
            ReadRawContent(quotes, dollars, value);
        }
        else
        {
            _position++;
            ReadQuotedContent(dollars > 0, verbatim, value);
        }

        _literals.Add(new Literal(start, value.ToString().Trim()));
    }

    private void ReadQuotedContent(bool interpolated, bool verbatim, System.Text.StringBuilder value)
    {
        while (!AtEnd)
        {
            var current = Peek();

            if (current == '"' && verbatim && Peek(1) == '"')
            {
                Take(value, 2);
            }
            else if (current == '"')
            {
                _position++;
                return;
            }
            else if (current == '\\' && !verbatim)
            {
                Take(value, 2);
            }
            else if (current == '\n' && !verbatim)
            {
                throw Unreadable("a string is never closed");
            }
            else if (interpolated && current == '{' && Peek(1) == '{')
            {
                Take(value, 2);
            }
            else if (interpolated && current == '{')
            {
                ReadHole(braces: 1);
            }
            else
            {
                Take(value, 1);
            }
        }

        throw Unreadable("a string is never closed");
    }

    private void ReadRawContent(int quotes, int dollars, System.Text.StringBuilder value)
    {
        while (!AtEnd)
        {
            if (Peek() == '"')
            {
                var run = RunOf('"');
                if (run >= quotes)
                {
                    Take(value, run - quotes);
                    _position += quotes;
                    return;
                }

                Take(value, run);
            }
            else if (dollars > 0 && Peek() == '{')
            {
                var run = RunOf('{');
                if (run >= dollars)
                {
                    Take(value, run - dollars);
                    ReadHole(dollars);
                }
                else
                {
                    Take(value, run);
                }
            }
            else
            {
                Take(value, 1);
            }
        }

        throw Unreadable("a raw string is never closed");
    }

    private void ReadHole(int braces)
    {
        _position += braces;
        ReadCode(insideHole: true);
        _position += braces;
    }

    private void ReadCharacter()
    {
        _position++;
        while (!AtEnd && Peek() != '\'')
        {
            if (Peek() == '\n')
            {
                throw Unreadable("a character literal is never closed");
            }

            var escaped = Peek() == '\\';
            BlankInCode();
            if (escaped)
            {
                BlankInCode();
            }
        }

        _position++;
    }

    private void Take(System.Text.StringBuilder value, int count)
    {
        for (; count > 0 && !AtEnd; count--)
        {
            value.Append(Peek());
            BlankInCode();
        }
    }

    private void BlankInCode()
    {
        if (!AtEnd && _code[_position] != '\n')
        {
            _code[_position] = ' ';
        }

        _position++;
    }

    private void BlankComment(int end)
    {
        for (; _position < end; _position++)
        {
            if (_source[_position] != '\n')
            {
                _code[_position] = ' ';
                _withoutComments[_position] = ' ';
            }
        }
    }

    private int EndOfLine()
    {
        var end = _source.IndexOf('\n', _position);
        return end < 0 ? _source.Length : end;
    }

    private bool IsFirstOnLine()
    {
        for (var i = _position - 1; i >= 0 && _source[i] != '\n'; i--)
        {
            if (!char.IsWhiteSpace(_source[i]) && _source[i] != '\uFEFF')
            {
                return false;
            }
        }

        return true;
    }

    private int RunOf(char character)
    {
        var length = 0;
        while (Peek(length) == character)
        {
            length++;
        }

        return length;
    }

    private FormatException Unreadable(string reason)
        => new($"Line {LineOf(Math.Min(_position, _source.Length))}: {reason}.");
}
