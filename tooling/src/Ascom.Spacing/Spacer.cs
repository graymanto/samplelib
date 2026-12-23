// Inserts blank lines between groups of statements inside blocks.
// Only ever adds a single end-of-line trivia before a statement; never changes code.
// Usage: dotnet run --project tooling/src/Ascom.Spacing -- [--check] <file-or-dir>...

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

static class Spacer
{
    enum Kind
    {
        Declaration,
        Expression,
        ShortIf,
        Guard,
        Jump,
        Compound,
        Other,
    }

    public static (string, int) Process(string text)
    {
        var tree = CSharpSyntaxTree.ParseText(text);
        var root = tree.GetRoot();
        var eol = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var targets = new HashSet<SyntaxToken>();

        foreach (var node in root.DescendantNodes())
        {
            var statements = node switch
            {
                BlockSyntax b => b.Statements,
                SwitchSectionSyntax s => s.Statements,
                _ => default,
            };

            for (var i = 1; i < statements.Count; i++)
            {
                var a = statements[i - 1];
                var b = statements[i];

                if (HasBlankOrDirective(b) || !NeedsBlank(tree, statements, i))
                    continue;

                targets.Add(b.GetFirstToken());
            }
        }

        if (targets.Count == 0)
            return (text, 0);

        var updated = root.ReplaceTokens(targets, (t, _) =>
            t.WithLeadingTrivia(t.LeadingTrivia.Insert(0, SyntaxFactory.EndOfLine(eol)))
        );

        return (updated.ToFullString(), targets.Count);
    }

    static bool NeedsBlank(SyntaxTree tree, SyntaxList<StatementSyntax> statements, int i)
    {
        var a = statements[i - 1];
        var b = statements[i];
        var ka = KindOf(a);
        var kb = KindOf(b);

        // A comment introduces the next chunk of work.
        if (b.GetLeadingTrivia().Any(IsComment))
            return true;

        // `var x = ...;` followed by `if (x is null) ...` reads as one unit.
        if (kb is Kind.ShortIf or Kind.Guard && Attaches(a, (IfStatementSyntax)b))
            return false;

        // Stacked guard clauses stay together.
        if (ka == Kind.Guard && kb == Kind.Guard)
            return false;

        if (ka is Kind.Compound or Kind.Guard || kb == Kind.Compound)
            return true;

        if (IsMultiLine(tree, a, ka) || IsMultiLine(tree, b, kb))
            return true;

        // Small blocks read fine without further splitting.
        if (statements.Count < 4)
            return false;

        // Final return/throw after a run of work.
        if (kb == Kind.Jump)
            return i == statements.Count - 1;

        return ka != kb;
    }

    static Kind KindOf(StatementSyntax s) =>
        s switch
        {
            LocalDeclarationStatementSyntax => Kind.Declaration,
            ExpressionStatementSyntax => Kind.Expression,
            ReturnStatementSyntax
            or ThrowStatementSyntax
            or BreakStatementSyntax
            or ContinueStatementSyntax
            or YieldStatementSyntax
            or GotoStatementSyntax => Kind.Jump,
            IfStatementSyntax { Else: null, Statement: not BlockSyntax } i => KindOf(i.Statement)
            == Kind.Jump
                ? Kind.Guard
                : Kind.ShortIf,
            EmptyStatementSyntax => Kind.Other,
            _ => Kind.Compound,
        };

    // A braceless `if` spanning two lines (condition + body) is treated as a single unit.
    static bool IsMultiLine(SyntaxTree tree, StatementSyntax s, Kind kind)
    {
        var span = tree.GetLineSpan(s.Span);
        var lines = span.EndLinePosition.Line - span.StartLinePosition.Line + 1;

        return kind is Kind.ShortIf or Kind.Guard ? lines > 2 : lines > 1;
    }

    static bool Attaches(StatementSyntax a, IfStatementSyntax b)
    {
        HashSet<string> names = a switch
        {
            LocalDeclarationStatementSyntax d => d
                .Declaration.Variables.Select(v => v.Identifier.ValueText)
                .ToHashSet(StringComparer.Ordinal),
            ExpressionStatementSyntax { Expression: AssignmentExpressionSyntax asg } => asg
                .Left.DescendantNodesAndSelf()
                .OfType<IdentifierNameSyntax>()
                .Select(x => x.Identifier.ValueText)
                .ToHashSet(StringComparer.Ordinal),
            _ => [],
        };

        return b
            .Condition.DescendantNodesAndSelf()
            .OfType<IdentifierNameSyntax>()
            .Any(x => names.Contains(x.Identifier.ValueText));
    }

    static bool HasBlankOrDirective(StatementSyntax s)
    {
        var trivia = s.GetLeadingTrivia();

        if (trivia.Any(t => t.IsDirective || t.IsKind(SyntaxKind.DisabledTextTrivia)))
            return true;

        // Leading trivia begins on a fresh line; an EOL before any comment means a blank line exists.
        foreach (var t in trivia)
        {
            if (t.IsKind(SyntaxKind.EndOfLineTrivia))
                return true;

            if (!t.IsKind(SyntaxKind.WhitespaceTrivia))
                return false;
        }

        return false;
    }

    static bool IsComment(SyntaxTrivia t) =>
        t.IsKind(SyntaxKind.SingleLineCommentTrivia)
        || t.IsKind(SyntaxKind.MultiLineCommentTrivia)
        || t.IsKind(SyntaxKind.SingleLineDocumentationCommentTrivia);
}
