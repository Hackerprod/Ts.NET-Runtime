using System.Collections.Immutable;

namespace TypeSharp.Syntax;

// Coordinates are from the original source, including for nested substitutions.
internal sealed record TemplateSegment(string Raw, string? Cooked, SourceRange Range);
internal sealed record TemplateToken(ImmutableArray<TemplateSegment> Segments,
    ImmutableArray<ImmutableArray<Token>> Substitutions, SourceLocation End);
internal sealed record TemplateRegex(string Pattern, string Flags);
