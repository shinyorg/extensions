; Shipped analyzer releases
; https://github.com/dotnet/roslyn-analyzers/blob/main/src/Microsoft.CodeAnalysis.Analyzers/ReleaseTrackingAnalyzers.Help.md

## Release 6.0

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|-------
SJSON002 | Shiny.Extensions.Serialization | Error | [ShinyJsonInclude] doesn't support unbound generic types
SJSON003 | Shiny.Extensions.Serialization | Warning | A [ShinyJsonInclude] type isn't declared in any JsonSerializerContext
