// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

namespace AvsSplice.Core.Import;

internal sealed class AvsParser
{
    private readonly List<AvsToken> _tokens;
    private int _pos;

    private AvsParser(List<AvsToken> tokens) => _tokens = tokens;

    public static List<AvsStmt> Parse(string source)
    {
        var tokens = AvsLexer.Tokenize(source);
        return new AvsParser(tokens).ParseProgram();
    }

    private AvsToken Current => _pos < _tokens.Count ? _tokens[_pos] : _tokens[^1];
    private AvsToken Peek(int offset) => _pos + offset < _tokens.Count ? _tokens[_pos + offset] : _tokens[^1];

    private AvsToken Advance()
    {
        var t = Current;
        if (_pos < _tokens.Count - 1) _pos++;
        return t;
    }

    private bool Match(AvsTokenKind kind)
    {
        if (Current.Kind != kind) return false;
        Advance();
        return true;
    }

    private AvsToken Expect(AvsTokenKind kind, string expected)
    {
        if (Current.Kind == kind) return Advance();
        throw new AvsSyntaxException($"Expected {expected}, found '{Current.Text}'.", Current.Line);
    }

    private void SkipNewlines()
    {
        while (Current.Kind == AvsTokenKind.Newline) Advance();
    }

    private List<AvsStmt> ParseProgram()
    {
        var stmts = new List<AvsStmt>();
        SkipNewlines();
        while (Current.Kind != AvsTokenKind.Eof)
        {
            stmts.Add(ParseStatement());
            SkipNewlines();
        }
        return stmts;
    }

    private List<AvsStmt> ParseBlock()
    {
        SkipNewlines();
        Expect(AvsTokenKind.LBrace, "'{'");
        var stmts = new List<AvsStmt>();
        SkipNewlines();
        while (Current.Kind != AvsTokenKind.RBrace && Current.Kind != AvsTokenKind.Eof)
        {
            stmts.Add(ParseStatement());
            SkipNewlines();
        }
        Expect(AvsTokenKind.RBrace, "'}'");
        return stmts;
    }

    private List<AvsStmt> ParseBlockOrSingleStmt()
    {
        SkipNewlines();
        if (Current.Kind == AvsTokenKind.LBrace) return ParseBlock();
        return [ParseStatement()];
    }

    private AvsStmt ParseStatement()
    {
        SkipNewlines();
        int line = Current.Line;

        if (Current.Kind == AvsTokenKind.Function && Peek(1).Kind == AvsTokenKind.Ident)
            return ParseFuncDecl();

        if (Current.Kind == AvsTokenKind.Return)
        {
            Advance();
            if (Current.Kind is AvsTokenKind.Newline or AvsTokenKind.RBrace or AvsTokenKind.Eof)
                return new AvsReturnStmt(null, line);
            return new AvsReturnStmt(ParseExpr(), line);
        }

        if (Current.Kind == AvsTokenKind.If) return ParseIf();
        if (Current.Kind == AvsTokenKind.For) return ParseFor();
        if (Current.Kind == AvsTokenKind.While) return ParseWhile();
        if (Current.Kind == AvsTokenKind.Try) return ParseTryCatch();
        if (Match(AvsTokenKind.Break)) return new AvsBreakStmt(line);
        if (Match(AvsTokenKind.Continue)) return new AvsContinueStmt(line);

        var expr = ParseExpr();
        return new AvsExprStmt(expr, line);
    }

    private AvsFuncDeclStmt ParseFuncDecl()
    {
        int line = Expect(AvsTokenKind.Function, "'function'").Line;
        string name = Expect(AvsTokenKind.Ident, "function name").Text;
        var parms = ParseParamList();
        var body = ParseBlock();
        return new AvsFuncDeclStmt(name, parms, body, line);
    }

    private List<AvsParam> ParseParamList()
    {
        Expect(AvsTokenKind.LParen, "'('");
        SkipNewlines();
        var parms = new List<AvsParam>();
        while (Current.Kind != AvsTokenKind.RParen && Current.Kind != AvsTokenKind.Eof)
        {
            string? typeName = null;
            string paramName;
            bool isOptional;

            if (Current.Kind == AvsTokenKind.String)
            {
                paramName = Advance().Text;
                isOptional = true;
            }
            else if (Current.Kind == AvsTokenKind.Ident)
            {
                string first = Advance().Text;
                if (Current.Kind == AvsTokenKind.String)
                {
                    typeName = first;
                    paramName = Advance().Text;
                    isOptional = true;
                }
                else if (Current.Kind == AvsTokenKind.Ident)
                {
                    typeName = first;
                    paramName = Advance().Text;
                    isOptional = false;
                }
                else
                {
                    paramName = first;
                    isOptional = false;
                }
            }
            else
            {
                throw new AvsSyntaxException($"Expected parameter name, found '{Current.Text}'.", Current.Line);
            }

            parms.Add(new AvsParam(typeName, paramName, isOptional));
            SkipNewlines();
            if (!Match(AvsTokenKind.Comma)) break;
            SkipNewlines();
        }
        Expect(AvsTokenKind.RParen, "')'");
        return parms;
    }

    private AvsIfStmt ParseIf()
    {
        int line = Expect(AvsTokenKind.If, "'if'").Line;
        Expect(AvsTokenKind.LParen, "'('");
        SkipNewlines();
        var cond = ParseExpr();
        SkipNewlines();
        Expect(AvsTokenKind.RParen, "')'");
        var thenBody = ParseBlockOrSingleStmt();

        int save = _pos;
        SkipNewlines();
        IReadOnlyList<AvsStmt>? elseBody = null;
        if (Match(AvsTokenKind.Else))
        {
            SkipNewlines();
            if (Current.Kind == AvsTokenKind.If)
                elseBody = [ParseIf()];
            else
                elseBody = ParseBlockOrSingleStmt();
        }
        else
        {
            _pos = save;
        }
        return new AvsIfStmt(cond, thenBody, elseBody, line);
    }

    private AvsForStmt ParseFor()
    {
        int line = Expect(AvsTokenKind.For, "'for'").Line;
        Expect(AvsTokenKind.LParen, "'('");
        SkipNewlines();
        string varName = Expect(AvsTokenKind.Ident, "loop variable").Text;
        Expect(AvsTokenKind.Eq, "'='");
        var start = ParseExpr();
        Expect(AvsTokenKind.Comma, "','");
        SkipNewlines();
        var limit = ParseExpr();
        AvsExpr? step = null;
        if (Match(AvsTokenKind.Comma))
        {
            SkipNewlines();
            step = ParseExpr();
        }
        SkipNewlines();
        Expect(AvsTokenKind.RParen, "')'");
        var body = ParseBlockOrSingleStmt();
        return new AvsForStmt(varName, start, limit, step, body, line);
    }

    private AvsWhileStmt ParseWhile()
    {
        int line = Expect(AvsTokenKind.While, "'while'").Line;
        Expect(AvsTokenKind.LParen, "'('");
        SkipNewlines();
        var cond = ParseExpr();
        SkipNewlines();
        Expect(AvsTokenKind.RParen, "')'");
        var body = ParseBlockOrSingleStmt();
        return new AvsWhileStmt(cond, body, line);
    }

    private AvsTryCatchStmt ParseTryCatch()
    {
        int line = Expect(AvsTokenKind.Try, "'try'").Line;
        var tryBody = ParseBlock();
        SkipNewlines();
        Expect(AvsTokenKind.Catch, "'catch'");
        Expect(AvsTokenKind.LParen, "'('");
        string errVar = Expect(AvsTokenKind.Ident, "catch variable").Text;
        Expect(AvsTokenKind.RParen, "')'");
        var catchBody = ParseBlock();
        return new AvsTryCatchStmt(tryBody, errVar, catchBody, line);
    }

    // ---- Expressions -----------------------------------------------------------------

    private AvsExpr ParseExpr() => ParseAssignment();

    private AvsExpr ParseAssignment()
    {
        int line = Current.Line;
        if (Current.Kind == AvsTokenKind.Global && Peek(1).Kind == AvsTokenKind.Ident && Peek(2).Kind == AvsTokenKind.Eq)
        {
            Advance();
            string name = Advance().Text;
            Advance(); // =
            SkipNewlines();
            return new AvsAssignExpr(name, true, ParseAssignment(), line);
        }
        if (Current.Kind == AvsTokenKind.Ident && Peek(1).Kind == AvsTokenKind.Eq)
        {
            string name = Advance().Text;
            Advance(); // =
            SkipNewlines();
            return new AvsAssignExpr(name, false, ParseAssignment(), line);
        }
        return ParseTernary();
    }

    private AvsExpr ParseTernary()
    {
        var cond = ParseOr();
        if (Current.Kind == AvsTokenKind.Question)
        {
            int line = Advance().Line;
            SkipNewlines();
            var whenTrue = ParseExpr();
            SkipNewlines();
            Expect(AvsTokenKind.Colon, "':'");
            SkipNewlines();
            var whenFalse = ParseExpr();
            return new AvsTernaryExpr(cond, whenTrue, whenFalse, line);
        }
        return cond;
    }

    private AvsExpr ParseOr()
    {
        var left = ParseAnd();
        while (Current.Kind == AvsTokenKind.OrOr)
        {
            int line = Advance().Line;
            SkipNewlines();
            left = new AvsBinaryExpr("||", left, ParseAnd(), line);
        }
        return left;
    }

    private AvsExpr ParseAnd()
    {
        var left = ParseEquality();
        while (Current.Kind == AvsTokenKind.AndAnd)
        {
            int line = Advance().Line;
            SkipNewlines();
            left = new AvsBinaryExpr("&&", left, ParseEquality(), line);
        }
        return left;
    }

    private AvsExpr ParseEquality()
    {
        var left = ParseRelational();
        while (Current.Kind is AvsTokenKind.EqEq or AvsTokenKind.NotEq)
        {
            var op = Advance();
            SkipNewlines();
            left = new AvsBinaryExpr(op.Kind == AvsTokenKind.EqEq ? "==" : "!=", left, ParseRelational(), op.Line);
        }
        return left;
    }

    private AvsExpr ParseRelational()
    {
        var left = ParseAdditive();
        while (Current.Kind is AvsTokenKind.Lt or AvsTokenKind.LtEq or AvsTokenKind.Gt or AvsTokenKind.GtEq)
        {
            var op = Advance();
            SkipNewlines();
            left = new AvsBinaryExpr(op.Text, left, ParseAdditive(), op.Line);
        }
        return left;
    }

    private AvsExpr ParseAdditive()
    {
        var left = ParseMultiplicative();
        while (Current.Kind is AvsTokenKind.Plus or AvsTokenKind.PlusPlus or AvsTokenKind.Minus)
        {
            var op = Advance();
            SkipNewlines();
            left = new AvsBinaryExpr(op.Text, left, ParseMultiplicative(), op.Line);
        }
        return left;
    }

    private AvsExpr ParseMultiplicative()
    {
        var left = ParseUnary();
        while (Current.Kind is AvsTokenKind.Star or AvsTokenKind.Slash or AvsTokenKind.Percent)
        {
            var op = Advance();
            SkipNewlines();
            left = new AvsBinaryExpr(op.Text, left, ParseUnary(), op.Line);
        }
        return left;
    }

    private AvsExpr ParseUnary()
    {
        if (Current.Kind is AvsTokenKind.Minus or AvsTokenKind.Plus or AvsTokenKind.Bang)
        {
            var op = Advance();
            return new AvsUnaryExpr(op.Text, ParseUnary(), op.Line);
        }
        return ParsePostfix();
    }

    private AvsExpr ParsePostfix()
    {
        var expr = ParsePrimary();
        while (true)
        {
            if (Current.Kind == AvsTokenKind.Dot)
            {
                int line = Advance().Line;
                string name = Expect(AvsTokenKind.Ident, "method or property name after '.'").Text;
                if (Current.Kind == AvsTokenKind.LParen)
                {
                    var args = ParseArgList();
                    expr = new AvsCallExpr(expr, name, args, line);
                }
                else
                {
                    expr = new AvsCallExpr(expr, name, [], line);
                }
            }
            else if (Current.Kind == AvsTokenKind.LBracket)
            {
                int line = Advance().Line;
                SkipNewlines();
                var indices = new List<AvsExpr>();
                while (Current.Kind != AvsTokenKind.RBracket && Current.Kind != AvsTokenKind.Eof)
                {
                    indices.Add(ParseExpr());
                    SkipNewlines();
                    if (!Match(AvsTokenKind.Comma)) break;
                    SkipNewlines();
                }
                Expect(AvsTokenKind.RBracket, "']'");
                expr = new AvsIndexExpr(expr, indices, line);
            }
            else
            {
                break;
            }
        }
        return expr;
    }

    private AvsExpr ParsePrimary()
    {
        var tok = Current;
        switch (tok.Kind)
        {
            case AvsTokenKind.Int:
                Advance();
                return new AvsIntExpr(tok.IntValue, tok.Line);
            case AvsTokenKind.Float:
                Advance();
                return new AvsFloatExpr(tok.FloatValue, tok.Line);
            case AvsTokenKind.String:
                Advance();
                return new AvsStringExpr(tok.Text, tok.Line);
            case AvsTokenKind.Bool:
                Advance();
                return new AvsBoolExpr(tok.BoolValue, tok.Line);
            case AvsTokenKind.Ident:
                Advance();
                if (Current.Kind == AvsTokenKind.LParen)
                    return new AvsCallExpr(null, tok.Text, ParseArgList(), tok.Line);
                return new AvsIdentExpr(tok.Text, tok.Line);
            case AvsTokenKind.LParen:
                Advance();
                SkipNewlines();
                var inner = ParseExpr();
                SkipNewlines();
                Expect(AvsTokenKind.RParen, "')'");
                return inner;
            case AvsTokenKind.LBracket:
                return ParseArrayLiteral();
            case AvsTokenKind.Function:
                return ParseFuncLiteral();
            default:
                throw new AvsSyntaxException($"Unexpected token '{tok.Text}'.", tok.Line);
        }
    }

    private AvsArrayExpr ParseArrayLiteral()
    {
        int line = Expect(AvsTokenKind.LBracket, "'['").Line;
        SkipNewlines();
        var elems = new List<AvsExpr>();
        while (Current.Kind != AvsTokenKind.RBracket && Current.Kind != AvsTokenKind.Eof)
        {
            elems.Add(ParseExpr());
            SkipNewlines();
            if (!Match(AvsTokenKind.Comma)) break;
            SkipNewlines();
        }
        Expect(AvsTokenKind.RBracket, "']'");
        return new AvsArrayExpr(elems, line);
    }

    private AvsFuncLiteralExpr ParseFuncLiteral()
    {
        int line = Expect(AvsTokenKind.Function, "'function'").Line;
        var captures = new List<string>();
        if (Match(AvsTokenKind.LBracket))
        {
            SkipNewlines();
            while (Current.Kind != AvsTokenKind.RBracket && Current.Kind != AvsTokenKind.Eof)
            {
                captures.Add(Expect(AvsTokenKind.Ident, "captured variable name").Text);
                SkipNewlines();
                if (!Match(AvsTokenKind.Comma)) break;
                SkipNewlines();
            }
            Expect(AvsTokenKind.RBracket, "']'");
        }
        var parms = ParseParamList();
        var body = ParseBlock();
        return new AvsFuncLiteralExpr(captures, parms, body, line);
    }

    private List<AvsCallArg> ParseArgList()
    {
        Expect(AvsTokenKind.LParen, "'('");
        SkipNewlines();
        var args = new List<AvsCallArg>();
        while (Current.Kind != AvsTokenKind.RParen && Current.Kind != AvsTokenKind.Eof)
        {
            string? name = null;
            if (Current.Kind == AvsTokenKind.Ident && Peek(1).Kind == AvsTokenKind.Eq)
            {
                name = Advance().Text;
                Advance(); // =
                SkipNewlines();
            }
            var val = ParseExpr();
            args.Add(new AvsCallArg(name, val));
            SkipNewlines();
            if (!Match(AvsTokenKind.Comma)) break;
            SkipNewlines();
        }
        Expect(AvsTokenKind.RParen, "')'");
        return args;
    }
}
