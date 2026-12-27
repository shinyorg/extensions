; Unshipped analyzer release
; https://github.com/dotnet/roslyn-analyzers/blob/main/src/Microsoft.CodeAnalysis.Analyzers/ReleaseTrackingAnalyzers.Help.md

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|-------
SBIN000 | Shiny.Extensions.Serialization | Error | [ShinySerializable] is used but no binary format package is referenced
SBIN001 | Shiny.Extensions.Serialization | Error | A member's type can't be serialized
SBIN002 | Shiny.Extensions.Serialization | Error | The type has no usable constructor
SBIN003 | Shiny.Extensions.Serialization | Error | An open generic type can't be registered
SBIN004 | Shiny.Extensions.Serialization | Error | The type isn't accessible to generated code
SBIN005 | Shiny.Extensions.Serialization | Warning | A dictionary's keys have no string form for BSON
