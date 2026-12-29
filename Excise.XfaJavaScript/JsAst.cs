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
internal sealed record JsFunctionExpr(JsFunctionCode Code) : JsExpr;
/// <summary><c>/x/g</c>: a new object each time it is reached.</summary>
internal sealed record JsPatternExpr(JsPattern Pattern) : JsExpr;
/// <summary>Something the library leaves out, inside a function: it stops the script only when it is reached.</summary>
internal sealed record JsLeftOut(string Construct) : JsExpr;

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
internal sealed record JsContinue : JsStmt;
internal sealed record JsReturn(JsExpr? Value) : JsStmt;
/// <summary><c>for</c>, <c>while</c> and <c>do</c>: the parts it has not are null.</summary>
internal sealed record JsLoop(string Place, JsStmt? Init, JsExpr? Test, JsExpr? Step, JsStmt Body, bool TestFirst) : JsStmt;
internal sealed record JsForIn(string Place, JsStmt? Declare, JsExpr Target, JsExpr Over, JsStmt Body) : JsStmt;

/// <summary>What a script or a function declares, and what it does.</summary>
internal record JsScript(IReadOnlyCollection<string> Variables, IReadOnlyList<JsFunctionCode> Functions, IReadOnlyList<JsStmt> Body);

/// <summary>One function of the source. Compared by reference: two functions with the same text are not one.</summary>
internal sealed class JsFunctionCode(string name, string place, IReadOnlyList<string> parameters, JsScript script)
{
    public string Name { get; } = name;
    public string Place { get; } = place;
    public IReadOnlyList<string> Parameters { get; } = parameters;
    public JsScript Script { get; } = script;
    /// <summary>Its own name is a variable inside it: <c>var f = function again() { again(); }</c>.</summary>
    public bool IsExpression { get; init; }
}
