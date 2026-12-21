module MiniFlux.Pipeline

open MiniFlux.CoreTypes

let eval (maxSteps: int) (source: string) : Result<Value, MiniFluxError> =
    match Lexer.tokenize source with
    | Error e -> Error e
    | Ok tokens ->
        match Parser.parse tokens with
        | Error e -> Error e
        | Ok program ->
            match Checker.check program with
            | Error e -> Error e
            | Ok () -> Vm.run maxSteps program
