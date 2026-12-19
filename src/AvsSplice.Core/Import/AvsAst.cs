// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

namespace AvsSplice.Core.Import;

internal abstract record AvsStmt(int Line);

internal sealed record AvsExprStmt(AvsExpr Expr, int Line) : AvsStmt(Line);

internal sealed record AvsReturnStmt(AvsExpr? Value, int Line) : AvsStmt(Line);

internal sealed record AvsParam(string? TypeName, string Name, bool IsOptional);

internal sealed record AvsFuncDeclStmt(
    string Name,
    IReadOnlyList<AvsParam> Params,
    IReadOnlyList<AvsStmt> Body,
    int Line) : AvsStmt(Line);

internal sealed record AvsIfStmt(
    AvsExpr Condition,
    IReadOnlyList<AvsStmt> ThenBody,
    IReadOnlyList<AvsStmt>? ElseBody,
    int Line) : AvsStmt(Line);

internal sealed record AvsForStmt(
    string VarName,
    AvsExpr Start,
    AvsExpr Limit,
    AvsExpr? Step,
    IReadOnlyList<AvsStmt> Body,
    int Line) : AvsStmt(Line);

internal sealed record AvsWhileStmt(
    AvsExpr Condition,
    IReadOnlyList<AvsStmt> Body,
    int Line) : AvsStmt(Line);

internal sealed record AvsBreakStmt(int Line) : AvsStmt(Line);

internal sealed record AvsContinueStmt(int Line) : AvsStmt(Line);

internal sealed record AvsTryCatchStmt(
    IReadOnlyList<AvsStmt> TryBody,
    string CatchVar,
    IReadOnlyList<AvsStmt> CatchBody,
    int Line) : AvsStmt(Line);

// ---- Expressions ---------------------------------------------------------------------

internal abstract record AvsExpr(int Line);

internal sealed record AvsIntExpr(long Value, int Line) : AvsExpr(Line);

internal sealed record AvsFloatExpr(double Value, int Line) : AvsExpr(Line);

internal sealed record AvsStringExpr(string Value, int Line) : AvsExpr(Line);

internal sealed record AvsBoolExpr(bool Value, int Line) : AvsExpr(Line);

internal sealed record AvsIdentExpr(string Name, int Line) : AvsExpr(Line);

internal sealed record AvsArrayExpr(IReadOnlyList<AvsExpr> Elements, int Line) : AvsExpr(Line);

internal sealed record AvsUnaryExpr(string Op, AvsExpr Operand, int Line) : AvsExpr(Line);

internal sealed record AvsBinaryExpr(string Op, AvsExpr Left, AvsExpr Right, int Line) : AvsExpr(Line);

internal sealed record AvsTernaryExpr(AvsExpr Condition, AvsExpr WhenTrue, AvsExpr WhenFalse, int Line) : AvsExpr(Line);

internal sealed record AvsAssignExpr(string Name, bool IsGlobal, AvsExpr Value, int Line) : AvsExpr(Line);

internal sealed record AvsCallArg(string? Name, AvsExpr Value);

internal sealed record AvsCallExpr(AvsExpr? Target, string Name, IReadOnlyList<AvsCallArg> Args, int Line) : AvsExpr(Line);

internal sealed record AvsIndexExpr(AvsExpr Target, IReadOnlyList<AvsExpr> Indices, int Line) : AvsExpr(Line);

internal sealed record AvsFuncLiteralExpr(
    IReadOnlyList<string> Captures,
    IReadOnlyList<AvsParam> Params,
    IReadOnlyList<AvsStmt> Body,
    int Line) : AvsExpr(Line);
