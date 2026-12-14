; Unshipped analyzer release
; https://github.com/dotnet/roslyn-analyzers/blob/main/src/Microsoft.CodeAnalysis.Analyzers/ReleaseTrackingAnalyzers.Help.md

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|-------
XHG001  | XiHan    | Error    | Operation classes must implement IOperation<TRequest, TResponse>
XHG002  | XiHan    | Error    | Operation request and response types must be registered in a JsonSerializerContext
XHG003  | XiHan    | Error    | Operation IDs must follow the operation-id grammar
XHG004  | XiHan    | Disabled | Operations that rely on the implicit Expose.All default (no explicit Expose and no assembly OperationDefaults)
XHG005  | XiHan    | Error    | Write verbs (create, update, delete) cannot be declared read-only
XHG006  | XiHan    | Warning  | Dictionary key types must be supported by System.Text.Json
XHG007  | XiHan    | Error    | StepUpMaxAge must not be negative
XHG008  | XiHan    | Error    | HttpRoute must be '/template' or 'METHOD /template'
XHG009  | XiHan    | Error    | HttpRoute requires an operation exposed to HTTP
