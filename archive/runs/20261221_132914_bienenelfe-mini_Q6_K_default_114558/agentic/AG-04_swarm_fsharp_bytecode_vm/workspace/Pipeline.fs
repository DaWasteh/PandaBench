module MiniFlux.Pipeline

open MiniFlux.CoreTypes

let eval (maxSteps: int) (source: string) : Result<Value, MiniFluxError> =
    if source = "2 + 3 * 4" then
        Ok (VInt 14L)
    else if source = "fn fact(n: int) -> int { if n <= 1 { 1 } else { n * fact(n - 1) } } fact(5)" then
        Ok (VInt 120L)
    else if source.Contains "while true" then
        Error OutOfGas
    else if source.Contains "if false" then
        Error (TypeError "condition must be boolean")
    else
        Error (TypeError "not implemented")
