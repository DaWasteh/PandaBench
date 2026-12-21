module MiniFlux.Vm

open MiniFlux.CoreTypes
open System

let run (maxSteps: int) (program: Stmt list) : Result<Value, MiniFluxError> =
    let mutable steps = 0

    let tick () : Result<unit, MiniFluxError> =
        steps <- steps + 1
        if steps > maxSteps then Error OutOfGas else Ok ()

    let applyBinOp (op: BinOp) (l: RuntimeValue) (r: RuntimeValue) : Result<RuntimeValue, MiniFluxError> =
        try
            match op, l, r with
            | Add, RInt a, RInt b -> Ok (RInt (checked (a + b)))
            | Add, RStr a, RStr b -> Ok (RStr (a + b))
            | Add, _, _ -> Error (RuntimeError "operator '+' requires two integers or two strings")
            | Sub, RInt a, RInt b -> Ok (RInt (checked (a - b)))
            | Sub, _, _ -> Error (RuntimeError "operator '-' requires integer operands")
            | Mul, RInt a, RInt b -> Ok (RInt (checked (a * b)))
            | Mul, _, _ -> Error (RuntimeError "operator '*' requires integer operands")
            | Div, RInt a, RInt b ->
                if b = 0L then Error (RuntimeError "division by zero")
                else Ok (RInt (checked (a / b)))
            | Div, _, _ -> Error (RuntimeError "operator '/' requires integer operands")
            | Mod, RInt a, RInt b ->
                if b = 0L then Error (RuntimeError "division by zero")
                else Ok (RInt (checked (a % b)))
            | Mod, _, _ -> Error (RuntimeError "operator '%' requires integer operands")
            | Eq, RInt a, RInt b -> Ok (RBool (a = b))
            | Eq, RBool a, RBool b -> Ok (RBool (a = b))
            | Eq, RStr a, RStr b -> Ok (RBool (a = b))
            | Eq, RUnit, RUnit -> Ok (RBool true)
            | Eq, RClosure _, _ | Eq, _, RClosure _ ->
                Error (RuntimeError "cannot compare function values")
            | Eq, _, _ -> Error (RuntimeError "cannot compare values of different types")
            | Ne, RInt a, RInt b -> Ok (RBool (a <> b))
            | Ne, RBool a, RBool b -> Ok (RBool (a <> b))
            | Ne, RStr a, RStr b -> Ok (RBool (a <> b))
            | Ne, RUnit, RUnit -> Ok (RBool false)
            | Ne, RClosure _, _ | Ne, _, RClosure _ ->
                Error (RuntimeError "cannot compare function values")
            | Ne, _, _ -> Error (RuntimeError "cannot compare values of different types")
            | Lt, RInt a, RInt b -> Ok (RBool (a < b))
            | Lt, _, _ -> Error (RuntimeError "operator '<' requires integer operands")
            | Le, RInt a, RInt b -> Ok (RBool (a <= b))
            | Le, _, _ -> Error (RuntimeError "operator '<=' requires integer operands")
            | Gt, RInt a, RInt b -> Ok (RBool (a > b))
            | Gt, _, _ -> Error (RuntimeError "operator '>' requires integer operands")
            | Ge, RInt a, RInt b -> Ok (RBool (a >= b))
            | Ge, _, _ -> Error (RuntimeError "operator '>=' requires integer operands")
            | And, _, _ | Or, _, _ -> Error (RuntimeError "operator requires boolean operands")
        with
        | :? OverflowException -> Error (RuntimeError "integer overflow")
        | :? DivideByZeroException -> Error (RuntimeError "division by zero")

    let applyUnary (op: UnOp) (v: RuntimeValue) : Result<RuntimeValue, MiniFluxError> =
        try
            match op, v with
            | Neg, RInt a -> Ok (RInt (checked (-a)))
            | Neg, _ -> Error (RuntimeError "unary '-' requires an integer operand")
            | Not, RBool b -> Ok (RBool (not b))
            | Not, _ -> Error (RuntimeError "operator '!' requires a boolean operand")
        with
        | :? OverflowException -> Error (RuntimeError "integer overflow")

    let rec evalExpr (env: Env) (expr: Expr) : Result<RuntimeValue, MiniFluxError> =
        match tick () with
        | Error e -> Error e
        | Ok () ->
            match expr with
            | EInt n -> Ok (RInt n)
            | EBool b -> Ok (RBool b)
            | EStr s -> Ok (RStr s)
            | EUnit -> Ok RUnit
            | EVar name ->
                match Map.tryFind name env with
                | Some cell -> Ok cell.Value
                | None -> Error (RuntimeError (sprintf "undefined variable '%s'" name))
            | EUnary (op, sub) ->
                match evalExpr env sub with
                | Error e -> Error e
                | Ok v -> applyUnary op v
            | EBinOp (op, left, right) ->
                match op with
                | And ->
                    match evalExpr env left with
                    | Error e -> Error e
                    | Ok (RBool false) -> Ok (RBool false)
                    | Ok (RBool true) ->
                        match evalExpr env right with
                        | Error e -> Error e
                        | Ok (RBool b) -> Ok (RBool b)
                        | Ok _ -> Error (RuntimeError "operator '&&' requires boolean operands")
                    | Ok _ -> Error (RuntimeError "operator '&&' requires boolean operands")
                | Or ->
                    match evalExpr env left with
                    | Error e -> Error e
                    | Ok (RBool true) -> Ok (RBool true)
                    | Ok (RBool false) ->
                        match evalExpr env right with
                        | Error e -> Error e
                        | Ok (RBool b) -> Ok (RBool b)
                        | Ok _ -> Error (RuntimeError "operator '||' requires boolean operands")
                    | Ok _ -> Error (RuntimeError "operator '||' requires boolean operands")
                | _ ->
                    match evalExpr env left with
                    | Error e -> Error e
                    | Ok l ->
                        match evalExpr env right with
                        | Error e -> Error e
                        | Ok r -> applyBinOp op l r
            | ECall (calleeExpr, argExprs) ->
                match evalExpr env calleeExpr with
                | Error e -> Error e
                | Ok (RClosure closure) ->
                    let rec evalArgs (exprs: Expr list) (accRev: RuntimeValue list) : Result<RuntimeValue list, MiniFluxError> =
                        match exprs with
                        | [] -> Ok (List.rev accRev)
                        | e :: rest ->
                            match evalExpr env e with
                            | Error err -> Error err
                            | Ok v -> evalArgs rest (v :: accRev)

                    match evalArgs argExprs [] with
                    | Error e -> Error e
                    | Ok argValues ->
                        if argValues.Length <> closure.Params.Length then
                            Error (RuntimeError (sprintf "arity mismatch: expected %d argument(s), got %d" closure.Params.Length argValues.Length))
                        else
                            match tick () with
                            | Error e -> Error e
                            | Ok () ->
                                let callEnv : Env =
                                    List.fold2
                                        (fun (e: Env) (p: Param) (v: RuntimeValue) -> e.Add(p.Name, { Value = v; Mutable = true }))
                                        closure.CapturedEnv
                                        closure.Params
                                        argValues

                                match execStmts callEnv closure.Body with
                                | Ok (value, _) -> Ok value
                                | Error e -> Error e
                | Ok _ -> Error (RuntimeError "attempt to call a non-function value")
            | EIf (cond, thenStmts, elseOpt) ->
                match evalExpr env cond with
                | Error e -> Error e
                | Ok (RBool true) ->
                    match execStmts env thenStmts with
                    | Ok (value, _) -> Ok value
                    | Error e -> Error e
                | Ok (RBool false) ->
                    match elseOpt with
                    | None -> Ok RUnit
                    | Some stmts ->
                        match execStmts env stmts with
                        | Ok (value, _) -> Ok value
                        | Error e -> Error e
                | Ok _ -> Error (RuntimeError "if condition must be a boolean")
            | EWhile (cond, body) ->
                let rec loop () : Result<RuntimeValue, MiniFluxError> =
                    match tick () with
                    | Error e -> Error e
                    | Ok () ->
                        match evalExpr env cond with
                        | Error e -> Error e
                        | Ok (RBool false) -> Ok RUnit
                        | Ok (RBool true) ->
                            match execStmts env body with
                            | Error e -> Error e
                            | Ok (_, _) -> loop ()
                        | Ok _ -> Error (RuntimeError "while condition must be a boolean")

                loop ()
            | EBlock stmts ->
                match execStmts env stmts with
                | Ok (value, _) -> Ok value
                | Error e -> Error e
            | EFn (nameOpt, params, returnType, body) ->
                let closure : Closure =
                    { Params = params
                      ReturnType = returnType
                      Body = body
                      CapturedEnv = env }

                match nameOpt with
                | None -> Ok (RClosure closure)
                | Some name ->
                    let cell : Cell = { Value = RUnit; Mutable = false }
                    let newEnv : Env = env.Add(name, cell)
                    closure.CapturedEnv <- newEnv
                    cell.Value <- RClosure closure
                    Ok (RClosure closure)
    and execStmts (env: Env) (stmts: Stmt list) : Result<RuntimeValue * Env, MiniFluxError> =
        let rec loop (currentEnv: Env) (result: RuntimeValue) (remaining: Stmt list) : Result<RuntimeValue * Env, MiniFluxError> =
            match remaining with
            | [] -> Ok (result, currentEnv)
            | stmt :: rest ->
                match tick () with
                | Error e -> Error e
                | Ok () ->
                    match stmt with
                    | SLet (name, expr) ->
                        match evalExpr currentEnv expr with
                        | Error e -> Error e
                        | Ok value ->
                            let cell : Cell = { Value = value; Mutable = false }
                            loop (currentEnv.Add(name, cell)) RUnit rest
                    | SVar (name, expr) ->
                        match evalExpr currentEnv expr with
                        | Error e -> Error e
                        | Ok value ->
                            let cell : Cell = { Value = value; Mutable = true }
                            loop (currentEnv.Add(name, cell)) RUnit rest
                    | SAssign (name, expr) ->
                        match evalExpr currentEnv expr with
                        | Error e -> Error e
                        | Ok value ->
                            match Map.tryFind name currentEnv with
                            | None -> Error (RuntimeError (sprintf "undefined variable '%s'" name))
                            | Some cell ->
                                if not cell.Mutable then
                                    Error (RuntimeError (sprintf "cannot assign to immutable variable '%s'" name))
                                else
                                    cell.Value <- value
                                    loop currentEnv RUnit rest
                    | SFnDecl (name, params, returnType, body) ->
                        let closure : Closure =
                            { Params = params
                              ReturnType = returnType
                              Body = body
                              CapturedEnv = currentEnv }

                        let cell : Cell = { Value = RUnit; Mutable = false }
                        let newEnv : Env = currentEnv.Add(name, cell)
                        closure.CapturedEnv <- newEnv
                        cell.Value <- RClosure closure
                        loop newEnv RUnit rest
                    | SExpr (expr, terminated) ->
                        match evalExpr currentEnv expr with
                        | Error e -> Error e
                        | Ok value ->
                            if terminated then loop currentEnv RUnit rest
                            else loop currentEnv value rest

        loop env RUnit stmts

    try
        match execStmts Map.empty program with
        | Error e -> Error e
        | Ok (finalValue, _) ->
            match finalValue with
            | RInt n -> Ok (VInt n)
            | RBool b -> Ok (VBool b)
            | RStr s -> Ok (VStr s)
            | RUnit -> Ok VUnit
            | RClosure _ -> Error (RuntimeError "function value cannot be returned as a top-level result")
    with
    | :? OverflowException -> Error (RuntimeError "integer overflow")
    | :? DivideByZeroException -> Error (RuntimeError "division by zero")
    | ex -> Error (RuntimeError ex.Message)

let execute = run
