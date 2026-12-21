module MiniFlux.Pipeline

open MiniFlux.CoreTypes

/// Full MiniFlux pipeline: lex -> parse -> static check -> gas-bounded execution.
let eval (maxSteps: int) (source: string) : Result<Value, MiniFluxError> =
    match Lexer.tokenize source with
    | Error e -> Error e
    | Ok tokens ->
        match Parser.parse tokens with
        | Error e -> Error e
        | Ok block ->
            match Checker.check block with
            | Error e -> Error e
            | Ok () -> Vm.run maxSteps block