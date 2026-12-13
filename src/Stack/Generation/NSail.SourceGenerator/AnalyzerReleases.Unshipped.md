; Unshipped analyzer release
; https://github.com/dotnet/roslyn-analyzers/blob/main/src/Microsoft.CodeAnalysis.Analyzers/ReleaseTrackingAnalyzers.Help.md

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|-------
NSG001 | NSail.Generation | Error | A route token has no route-bound property on the message.
NSG002 | NSail.Generation | Error | A [Pushed] type does not implement IMessage.
NSG003 | NSail.Generation | Error | A [Pushed] event declares or inherits a public property.
NSG004 | NSail.Generation | Error | An organization axis would be mapped by name alone.
NSG005 | NSail.Generation | Error | A [Primitive] member's type differs from its source's.
NSG006 | NSail.Generation | Error | A mapped member has no conversion from its source.
NSG007 | NSail.Generation | Error | A mapped type has no parameterless constructor.
NSG008 | NSail.Generation | Error | [MapFrom] names a type that is not a class.
NSG009 | NSail.Generation | Error | A projection cannot carry one of its source's derived types.
NSG010 | NSail.Generation | Error | [MapFrom] or [MapTo] is declared on an open generic type.
NSG011 | NSail.Generation | Warning | A [MapFrom] source member is written to no member of the entity.
NSG012 | NSail.Generation | Warning | A [MapTo] target member is read from no member of the entity.
NSG013 | NSail.Generation | Error | An Ignore entry names a member the type does not declare.
NSG014 | NSail.Generation | Error | A [Queue] message returns a result.
NSG015 | NSail.Generation | Error | A [Queue] message also carries [Http].
NSG016 | NSail.Generation | Error | [Throttled] Identity names a property that is not a public string bound from the body under its own name.
NSG017 | NSail.Generation | Error | A route segment mixes a token with literal text.
NSG018 | NSail.Generation | Error | A route-bound member has no token in the route.
NSG019 | NSail.Generation | Error | Two messages share a verb and a normalised route.
NSG020 | NSail.Generation | Error | [Source] names an assembly the compilation does not reference.
NSG021 | NSail.Generation | Error | A generated holder is nested, generic, not a partial class or in the global namespace.
NSG022 | NSail.Generation | Error | A generated holder has no IServiceCollection parameter.
NSG023 | NSail.Generation | Error | An [Http] message declares no path.
NSG024 | NSail.Generation | Error | A header-bound member is a collection.
NSG025 | NSail.Generation | Error | A [MapFrom] member reads a nullable into a non-nullable member that is not a key.
NSG026 | NSail.Generation | Error | An [Http] message has an init-only member that is not required.
NSG027 | NSail.Generation | Error | An [Http] message has no public parameterless constructor.
