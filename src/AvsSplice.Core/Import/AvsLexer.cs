// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.Globalization;
using System.Text;

namespace AvsSplice.Core.Import;

internal enum AvsTokenKind
{
    Eof,
    Newline,
    Int,
    Float,
    String,
    Bool,
    Ident,

    // Keywords
    Function,
    Return,
    Global,
    If,
    Else,
    For,
    While,
    Break,
    Continue,
    Try,
    Catch,

    // Operators & punctuation
    Plus,        // +
    PlusPlus,    // ++
    Minus,       // -
    Star,        // *
    Slash,       // /
    Percent,     // %
    Eq,          // =
    EqEq,        // ==
    NotEq,       // != or <>
    Lt,          // <
    LtEq,        // <=
    Gt,          // >
    GtEq,        // >=
    AndAnd,      // &&
    OrOr,        // ||
    Bang,        // !
    Question,    // ?
    Colon,       // :
    Dot,         // .
    Comma,       // ,
    LParen,      // (
    RParen,      // )
    LBrace,      // {
    RBrace,      // }
    LBracket,    // [
    RBracket,    // ]
}

internal readonly record struct AvsToken(
    AvsTokenKind Kind,
    string Text,
    int Line,
    long IntValue = 0,
    double FloatValue = 0,
    bool BoolValue = false);

internal sealed class AvsSyntaxException(string message, int line)
    : Exception($"Line {line}: {message}")
{
    public int Line { get; } = line;
}

internal sealed class AvsLexer
{
    private readonly string _src;
    private int _pos;
    private int _line = 1;

    private AvsLexer(string src) => _src = src;

    public static List<AvsToken> Tokenize(string source) => new AvsLexer(source).LexAll();

    private char Peek(int offset = 0) => _pos + offset < _src.Length ? _src[_pos + offset] : '\0';

    private char Advance()
    {
        char c = _src[_pos++];
        if (c == '\n') _line++;
        return c;
    }

    private List<AvsToken> LexAll()
    {
        var tokens = new List<AvsToken>();

        while (_pos < _src.Length)
        {
            char c = Peek();

            // Horizontal whitespace
            if (c is ' ' or '\t' or '\f' or '\v')
            {
                _pos++;
                continue;
            }

            // Line continuation at end of line: \ [spaces] (\r?\n)
            if (c == '\\')
            {
                int savePos = _pos;
                int saveLine = _line;
                _pos++;
                while (Peek() is ' ' or '\t') _pos++;
                if (Peek() == '\r' || Peek() == '\n')
                {
                    if (Peek() == '\r') _pos++;
                    if (Peek() == '\n') Advance();
                    continue;
                }
                // Leading backslash on a line (joins to previous line)
                if (tokens.Count > 0 && tokens[^1].Kind == AvsTokenKind.Newline)
                {
                    tokens.RemoveAt(tokens.Count - 1);
                    continue;
                }
                // Stray backslash — skip to avoid infinite loop
                _pos = savePos + 1;
                _line = saveLine;
                continue;
            }

            // Newline
            if (c == '\r' || c == '\n')
            {
                int line = _line;
                if (c == '\r') _pos++;
                if (Peek() == '\n') Advance();
                if (tokens.Count > 0 && tokens[^1].Kind != AvsTokenKind.Newline)
                    tokens.Add(new AvsToken(AvsTokenKind.Newline, "\n", line));
                continue;
            }

            // Line comment: # ...
            if (c == '#')
            {
                while (_pos < _src.Length && Peek() != '\r' && Peek() != '\n') _pos++;
                continue;
            }

            // Block comment: /* ... */
            if (c == '/' && Peek(1) == '*')
            {
                _pos += 2;
                while (_pos < _src.Length && !(Peek() == '*' && Peek(1) == '/')) Advance();
                if (_pos < _src.Length) _pos += 2;
                continue;
            }

            // Nested block comment: [* ... *]
            if (c == '[' && Peek(1) == '*')
            {
                _pos += 2;
                int depth = 1;
                while (_pos < _src.Length && depth > 0)
                {
                    if (Peek() == '[' && Peek(1) == '*') { _pos += 2; depth++; }
                    else if (Peek() == '*' && Peek(1) == ']') { _pos += 2; depth--; }
                    else Advance();
                }
                continue;
            }

            // Escaped string: e"..." or E"..."
            if ((c == 'e' || c == 'E') && Peek(1) == '"')
            {
                tokens.Add(ReadEscapedString());
                continue;
            }

            // String literal: "..." or """..."""
            if (c == '"')
            {
                tokens.Add(ReadString());
                continue;
            }

            // Hex integer: $RRGGBB or $AARRGGBB
            if (c == '$')
            {
                tokens.Add(ReadHex());
                continue;
            }

            // Number: digit or .digit
            if (char.IsAsciiDigit(c) || (c == '.' && char.IsAsciiDigit(Peek(1))))
            {
                tokens.Add(ReadNumber());
                continue;
            }

            // Identifier or keyword
            if (char.IsAsciiLetter(c) || c == '_')
            {
                var tok = ReadIdentifier();
                if (tok.Kind == AvsTokenKind.Ident && tok.Text.Equals("__END__", StringComparison.OrdinalIgnoreCase))
                    break;
                tokens.Add(tok);
                continue;
            }

            // Operators & punctuation
            int tokLine = _line;
            switch (c)
            {
                case '+':
                    _pos++;
                    if (Peek() == '+') { _pos++; tokens.Add(new AvsToken(AvsTokenKind.PlusPlus, "++", tokLine)); }
                    else tokens.Add(new AvsToken(AvsTokenKind.Plus, "+", tokLine));
                    break;
                case '-': _pos++; tokens.Add(new AvsToken(AvsTokenKind.Minus, "-", tokLine)); break;
                case '*': _pos++; tokens.Add(new AvsToken(AvsTokenKind.Star, "*", tokLine)); break;
                case '/': _pos++; tokens.Add(new AvsToken(AvsTokenKind.Slash, "/", tokLine)); break;
                case '%': _pos++; tokens.Add(new AvsToken(AvsTokenKind.Percent, "%", tokLine)); break;
                case '=':
                    _pos++;
                    if (Peek() == '=') { _pos++; tokens.Add(new AvsToken(AvsTokenKind.EqEq, "==", tokLine)); }
                    else tokens.Add(new AvsToken(AvsTokenKind.Eq, "=", tokLine));
                    break;
                case '!':
                    _pos++;
                    if (Peek() == '=') { _pos++; tokens.Add(new AvsToken(AvsTokenKind.NotEq, "!=", tokLine)); }
                    else tokens.Add(new AvsToken(AvsTokenKind.Bang, "!", tokLine));
                    break;
                case '<':
                    _pos++;
                    if (Peek() == '=') { _pos++; tokens.Add(new AvsToken(AvsTokenKind.LtEq, "<=", tokLine)); }
                    else if (Peek() == '>') { _pos++; tokens.Add(new AvsToken(AvsTokenKind.NotEq, "<>", tokLine)); }
                    else tokens.Add(new AvsToken(AvsTokenKind.Lt, "<", tokLine));
                    break;
                case '>':
                    _pos++;
                    if (Peek() == '=') { _pos++; tokens.Add(new AvsToken(AvsTokenKind.GtEq, ">=", tokLine)); }
                    else tokens.Add(new AvsToken(AvsTokenKind.Gt, ">", tokLine));
                    break;
                case '&':
                    _pos++;
                    if (Peek() == '&') { _pos++; tokens.Add(new AvsToken(AvsTokenKind.AndAnd, "&&", tokLine)); }
                    else throw new AvsSyntaxException("Unexpected character '&'.", tokLine);
                    break;
                case '|':
                    _pos++;
                    if (Peek() == '|') { _pos++; tokens.Add(new AvsToken(AvsTokenKind.OrOr, "||", tokLine)); }
                    else throw new AvsSyntaxException("Unexpected character '|'.", tokLine);
                    break;
                case '?': _pos++; tokens.Add(new AvsToken(AvsTokenKind.Question, "?", tokLine)); break;
                case ':': _pos++; tokens.Add(new AvsToken(AvsTokenKind.Colon, ":", tokLine)); break;
                case '.': _pos++; tokens.Add(new AvsToken(AvsTokenKind.Dot, ".", tokLine)); break;
                case ',': _pos++; tokens.Add(new AvsToken(AvsTokenKind.Comma, ",", tokLine)); break;
                case '(': _pos++; tokens.Add(new AvsToken(AvsTokenKind.LParen, "(", tokLine)); break;
                case ')': _pos++; tokens.Add(new AvsToken(AvsTokenKind.RParen, ")", tokLine)); break;
                case '{': _pos++; tokens.Add(new AvsToken(AvsTokenKind.LBrace, "{", tokLine)); break;
                case '}': _pos++; tokens.Add(new AvsToken(AvsTokenKind.RBrace, "}", tokLine)); break;
                case '[': _pos++; tokens.Add(new AvsToken(AvsTokenKind.LBracket, "[", tokLine)); break;
                case ']': _pos++; tokens.Add(new AvsToken(AvsTokenKind.RBracket, "]", tokLine)); break;
                default:
                    throw new AvsSyntaxException($"Unexpected character '{c}'.", tokLine);
            }
        }

        tokens.Add(new AvsToken(AvsTokenKind.Eof, "", _line));
        return tokens;
    }

    private AvsToken ReadString()
    {
        int line = _line;
        if (Peek(1) == '"' && Peek(2) == '"')
        {
            _pos += 3;
            var sb = new StringBuilder();
            while (_pos < _src.Length)
            {
                if (Peek() == '"' && Peek(1) == '"' && Peek(2) == '"')
                {
                    // Handle 4+ trailing quotes (e.g. """abc"""" -> abc")
                    while (Peek(3) == '"') sb.Append(Advance());
                    _pos += 3;
                    return new AvsToken(AvsTokenKind.String, sb.ToString(), line);
                }
                sb.Append(Advance());
            }
            throw new AvsSyntaxException("Unterminated triple-quoted string.", line);
        }

        _pos++; // opening "
        var s = new StringBuilder();
        while (_pos < _src.Length && Peek() != '"')
            s.Append(Advance());
        if (_pos >= _src.Length)
            throw new AvsSyntaxException("Unterminated string literal.", line);
        _pos++; // closing "
        return new AvsToken(AvsTokenKind.String, s.ToString(), line);
    }

    private AvsToken ReadEscapedString()
    {
        int line = _line;
        _pos += 2; // e"
        var sb = new StringBuilder();
        while (_pos < _src.Length && Peek() != '"')
        {
            char c = Advance();
            if (c == '\\' && _pos < _src.Length)
            {
                char esc = Advance();
                switch (esc)
                {
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case '\\': sb.Append('\\'); break;
                    case '"': sb.Append('"'); break;
                    case '0': sb.Append('\0'); break;
                    case 'a': sb.Append('\a'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case 'v': sb.Append('\v'); break;
                    case 'x':
                        if (_pos + 2 <= _src.Length &&
                            int.TryParse(_src.AsSpan(_pos, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int hx))
                        {
                            sb.Append((char)hx);
                            _pos += 2;
                        }
                        break;
                    default:
                        sb.Append('\\');
                        sb.Append(esc);
                        break;
                }
            }
            else
            {
                sb.Append(c);
            }
        }
        if (_pos >= _src.Length)
            throw new AvsSyntaxException("Unterminated escaped string literal.", line);
        _pos++; // closing "
        return new AvsToken(AvsTokenKind.String, sb.ToString(), line);
    }

    private AvsToken ReadHex()
    {
        int line = _line;
        _pos++; // $
        int start = _pos;
        while (_pos < _src.Length && IsHexDigit(Peek())) _pos++;
        string hex = _src[start.._pos];
        if (hex.Length == 0)
            throw new AvsSyntaxException("Expected hexadecimal digits after '$'.", line);
        long val = long.Parse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        return new AvsToken(AvsTokenKind.Int, "$" + hex, line, IntValue: val);
    }

    private AvsToken ReadNumber()
    {
        int line = _line;
        int start = _pos;
        bool isFloat = false;
        while (char.IsAsciiDigit(Peek())) _pos++;
        if (Peek() == '.' && (char.IsAsciiDigit(Peek(1)) || !IsIdentStart(Peek(1))))
        {
            isFloat = true;
            _pos++;
            while (char.IsAsciiDigit(Peek())) _pos++;
        }
        string text = _src[start.._pos];
        if (isFloat)
        {
            double val = double.Parse(text, CultureInfo.InvariantCulture);
            return new AvsToken(AvsTokenKind.Float, text, line, FloatValue: val);
        }
        long iv = long.Parse(text, CultureInfo.InvariantCulture);
        return new AvsToken(AvsTokenKind.Int, text, line, IntValue: iv);
    }

    private AvsToken ReadIdentifier()
    {
        int line = _line;
        int start = _pos;
        while (char.IsAsciiLetterOrDigit(Peek()) || Peek() == '_') _pos++;
        string text = _src[start.._pos];
        return text.ToLowerInvariant() switch
        {
            "true" or "yes" => new AvsToken(AvsTokenKind.Bool, text, line, BoolValue: true),
            "false" or "no" => new AvsToken(AvsTokenKind.Bool, text, line, BoolValue: false),
            "function" => new AvsToken(AvsTokenKind.Function, text, line),
            "return" => new AvsToken(AvsTokenKind.Return, text, line),
            "global" => new AvsToken(AvsTokenKind.Global, text, line),
            "if" => new AvsToken(AvsTokenKind.If, text, line),
            "else" => new AvsToken(AvsTokenKind.Else, text, line),
            "for" => new AvsToken(AvsTokenKind.For, text, line),
            "while" => new AvsToken(AvsTokenKind.While, text, line),
            "break" => new AvsToken(AvsTokenKind.Break, text, line),
            "continue" => new AvsToken(AvsTokenKind.Continue, text, line),
            "try" => new AvsToken(AvsTokenKind.Try, text, line),
            "catch" => new AvsToken(AvsTokenKind.Catch, text, line),
            _ => new AvsToken(AvsTokenKind.Ident, text, line),
        };
    }

    private static bool IsHexDigit(char c) =>
        (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');

    private static bool IsIdentStart(char c) => char.IsAsciiLetter(c) || c == '_';
}
