namespace Excise.XfaJavaScript;

internal abstract record JsExpr;
internal sealed record JsNumber(double Value) : JsExpr;
internal sealed record JsString(string Value) : JsExpr;
internal sealed record JsLiteral(object? Value) : JsExpr;
internal sealed record JsThis : JsExpr;
internal sealed record JsName(string Name) : JsExpr;
internal sealed record JsUnary(string Op, JsExpr Operand) : JsExpr;
internal sealed record JsUpdate(string Op, JsExpr Target, bool Prefix) : JsExpr;
internal sealed record JsBinary(string Op, JsExpr Left, JsExpr Right) : JsExpr;
internal sealed record JsLogical(string Op, JsExpr Left, JsExpr Right) : JsExpr;
internal sealed record JsAssign(string Op, JsExpr Target, JsExpr Value) : JsExpr;
internal sealed record JsConditional(JsExpr Test, JsExpr Then, JsExpr Else) : JsExpr;
internal sealed record JsMember(JsExpr Target, string Name) : JsExpr;
internal sealed record JsIndex(JsExpr Target, JsExpr Index) : JsExpr;
internal sealed record JsCall(JsExpr Callee, IReadOnlyList<JsExpr> Arguments) : JsExpr;
internal sealed record JsNew(JsExpr Callee, IReadOnlyList<JsExpr> Arguments) : JsExpr;
internal sealed record JsArray(IReadOnlyList<JsExpr?> Elements) : JsExpr;
internal sealed record JsObject(IReadOnlyList<(string Key, JsExpr Value)> Properties) : JsExpr;
internal sealed record JsSequence(JsExpr Left, JsExpr Right) : JsExpr;

internal abstract record JsStmt;
internal sealed record JsEmpty : JsStmt;
internal sealed record JsExprStmt(JsExpr Expr) : JsStmt;
internal sealed record JsVar(IReadOnlyList<(string Name, JsExpr? Init)> Bindings) : JsStmt;
internal sealed record JsBlock(IReadOnlyList<JsStmt> Body) : JsStmt;
/// <summary>An if with its else-ifs side by side, so that a long chain does not count as deep nesting.</summary>
internal sealed record JsIf(IReadOnlyList<(JsExpr Test, JsStmt Then)> Branches, JsStmt? Else) : JsStmt;
internal sealed record JsSwitch(JsExpr Test, IReadOnlyList<JsSwitchCase> Cases) : JsStmt;
internal sealed record JsSwitchCase(JsExpr? Test, IReadOnlyList<JsStmt> Body);
internal sealed record JsTry(JsStmt Body, string? CatchName, JsStmt? Catch, JsStmt? Finally) : JsStmt;
internal sealed record JsThrow(JsExpr Value) : JsStmt;
internal sealed record JsBreak : JsStmt;
internal sealed record JsScript(IReadOnlyCollection<string> Variables, IReadOnlyList<JsStmt> Body);
