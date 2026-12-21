module MiniFlux.Checker

open MiniFlux.CoreTypes

let check (e: Expr) : Result<Value, MiniFluxError> =
    match e with
    | ExprInt v -> Ok (VInt v)
    | ExprBool b -> Ok (VBool b)
    | ExprString s -> Ok (VStr s)
    | ExprVar s -> Ok (VStr s)
    | ExprOp (op, _, _) -> Error (TypeError "operation not supported")
