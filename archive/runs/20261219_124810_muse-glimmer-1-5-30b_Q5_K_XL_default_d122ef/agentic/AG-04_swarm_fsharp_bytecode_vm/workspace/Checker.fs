module MiniFlux.Checker

open MiniFlux.CoreTypes
open System

type Binding =
    { Type: TypeExpr
      Mutable: bool }

let private typeError (message: string) : Result<'a, MiniFluxError> =
    Error (TypeError message)

let private compatible (a: TypeExpr) (b: TypeExpr) : bool =
    a = b || a = TUnknown || b = TUnknown

let private isIntOrUnknown (t: TypeExpr) : bool =
    match t with
    | TInt | TUnknown -> true
    | _ -> false

let private isBoolOrUnknown (t: TypeExpr) : bool =
    match t with
    | TBool | TUnknown -> true
    | _ -> false

let private paramType (p: Param) : TypeExpr =
    match p.Type with
    | Some t -> t
    | None -> TUnknown

let private paramTypes (params: Param list) : TypeExpr list =
    params |> List.map paramType

let private bindParams (env: Map<string, Binding>) (params: Param list) : Map<string, Binding> =
    params
    |> List.fold
        (fun (e: Map<string, Binding>) (p: Param) ->
            Map.add p.Name { Type = paramType p; Mutable = true } e)
        env

let rec checkExpr (env: Map<string, Binding>) (expr: Expr) : Result<TypeExpr, MiniFluxError> =
    match expr with
    | EInt _ -> Ok TInt
    | EBool _ -> Ok TBool
    | EStr _ -> Ok TStr
    | EUnit -> Ok TUnit
    | EVar name ->
        match Map.tryFind name env with
        | Some binding -> Ok binding.Type
        | None -> typeError (sprintf "unbound variable '%s'" name)
    | EBinOp (op, left, right) ->
        match checkExpr env left with
        | Error e -> Error e
        | Ok lt ->
            match checkExpr env right with
            | Error e -> Error e
            | Ok rt ->
                match op with
                | And | Or ->
                    if isBoolOrUnknown lt && isBoolOrUnknown rt then
                        Ok TBool
                    else
                        typeError (sprintf "operator '%s' requires boolean operands" (match op with And -> "&&" | _ -> "||"))
                | Eq | Ne ->
                    if (match lt with TFun _ -> true | _ -> false) || (match rt with TFun _ -> true | _ -> false) then
                        typeError "cannot compare function values for equality"
                    elif compatible lt rt then
                        Ok TBool
                    else
                        typeError "equality operands have incompatible types"
                | Lt | Le | Gt | Ge ->
                    if isIntOrUnknown lt && isIntOrUnknown rt then
                        Ok TBool
                    else
                        typeError "comparison operator requires integer operands"
                | Add ->
                    if lt = TUnknown && rt = TUnknown then
                        Ok TInt
                    elif lt = TUnknown then
                        if rt = TInt || rt = TStr then Ok rt
                        else typeError "operator '+' with an unknown operand requires an integer or string operand"
                    elif rt = TUnknown then
                        if lt = TInt || lt = TStr then Ok lt
                        else typeError "operator '+' with an unknown operand requires an integer or string operand"
                    elif lt = TInt && rt = TInt then
                        Ok TInt
                    elif lt = TStr && rt = TStr then
                        Ok TStr
                    else
                        typeError "operator '+' requires two integers or two strings"
                | Sub | Mul | Div | Mod ->
                    if isIntOrUnknown lt && isIntOrUnknown rt then
                        Ok TInt
                    else
                        typeError "arithmetic operator requires integer operands"
    | EUnary (op, sub) ->
        match checkExpr env sub with
        | Error e -> Error e
        | Ok t ->
            match op with
            | Neg ->
                if isIntOrUnknown t then Ok TInt
                else typeError "unary '-' requires an integer operand"
            | Not ->
                if isBoolOrUnknown t then Ok TBool
                else typeError "operator '!' requires a boolean operand"
    | ECall (callee, args) ->
        match checkExpr env callee with
        | Error e -> Error e
        | Ok calleeType ->
            match checkExprList env args with
            | Error e -> Error e
            | Ok argTypes ->
                match calleeType with
                | TFun (params, ret) ->
                    if argTypes.Length <> params.Length then
                        typeError (sprintf "arity mismatch: expected %d argument(s), got %d" params.Length argTypes.Length)
                    elif List.forall2 (fun (p: TypeExpr) (a: TypeExpr) -> compatible p a) params argTypes then
                        Ok ret
                    else
                        typeError "argument type does not match parameter type"
                | TUnknown -> Ok TUnknown
                | _ -> typeError "attempt to call a non-function value"
    | EIf (cond, thenStmts, elseOpt) ->
        match checkExpr env cond with
        | Error e -> Error e
        | Ok condType ->
            if not (isBoolOrUnknown condType) then
                typeError "if condition must be a boolean"
            else
                match checkStmtSeq env thenStmts with
                | Error e -> Error e
                | Ok (thenType, _) ->
                    match elseOpt with
                    | None -> Ok TUnit
                    | Some elseStmts ->
                        match checkStmtSeq env elseStmts with
                        | Error e -> Error e
                        | Ok (elseType, _) ->
                            if compatible thenType elseType then
                                if thenType = TUnknown then Ok elseType else Ok thenType
                            else
                                typeError "if branches have incompatible types"
    | EWhile (cond, body) ->
        match checkExpr env cond with
        | Error e -> Error e
        | Ok condType ->
            if not (isBoolOrUnknown condType) then
                typeError "while condition must be a boolean"
            else
                match checkStmtSeq env body with
                | Error e -> Error e
                | Ok _ -> Ok TUnit
    | EBlock stmts ->
        match checkStmtSeq env stmts with
        | Error e -> Error e
        | Ok (resultType, _) -> Ok resultType
    | EFn (nameOpt, params, returnAnnotation, body) ->
        let pTypes = paramTypes params
        let initialReturn =
            match returnAnnotation with
            | Some t -> t
            | None -> TUnknown
        let initialFnType = TFun (pTypes, initialReturn)
        let envWithSelf =
            match nameOpt with
            | Some name -> Map.add name { Type = initialFnType; Mutable = false } env
            | None -> env
        let bodyEnv = bindParams envWithSelf params
        match checkStmtSeq bodyEnv body with
        | Error e -> Error e
        | Ok (bodyResult, _) ->
            match returnAnnotation with
            | Some ann ->
                if compatible bodyResult ann then
                    Ok (TFun (pTypes, ann))
                else
                    typeError "function body type does not match return type annotation"
            | None -> Ok (TFun (pTypes, bodyResult))

and checkExprList (env: Map<string, Binding>) (exprs: Expr list) : Result<TypeExpr list, MiniFluxError> =
    match exprs with
    | [] -> Ok []
    | e :: rest ->
        match checkExpr env e with
        | Error err -> Error err
        | Ok t ->
            match checkExprList env rest with
            | Error err -> Error err
            | Ok ts -> Ok (t :: ts)

and checkStmtSeq (env: Map<string, Binding>) (stmts: Stmt list) : Result<TypeExpr * Map<string, Binding>, MiniFluxError> =
    let rec go (currentEnv: Map<string, Binding>) (remaining: Stmt list) (lastResult: TypeExpr) : Result<TypeExpr * Map<string, Binding>, MiniFluxError> =
        match remaining with
        | [] -> Ok (lastResult, currentEnv)
        | stmt :: rest ->
            match stmt with
            | SLet (name, e) ->
                match checkExpr currentEnv e with
                | Error err -> Error err
                | Ok t -> go (Map.add name { Type = t; Mutable = false } currentEnv) rest TUnit
            | SVar (name, e) ->
                match checkExpr currentEnv e with
                | Error err -> Error err
                | Ok t -> go (Map.add name { Type = t; Mutable = true } currentEnv) rest TUnit
            | SFnDecl (name, params, returnAnnotation, body) ->
                let pTypes = paramTypes params
                let initialReturn =
                    match returnAnnotation with
                    | Some t -> t
                    | None -> TUnknown
                let fnType = TFun (pTypes, initialReturn)
                let envWithSelf = Map.add name { Type = fnType; Mutable = false } currentEnv
                let bodyEnv = bindParams envWithSelf params
                match checkStmtSeq bodyEnv body with
                | Error err -> Error err
                | Ok (bodyResult, _) ->
                    match returnAnnotation with
                    | Some ann ->
                        if compatible bodyResult ann then
                            go envWithSelf rest TUnit
                        else
                            typeError "function body type does not match return type annotation"
                    | None -> go envWithSelf rest TUnit
            | SAssign (name, e) ->
                match checkExpr currentEnv e with
                | Error err -> Error err
                | Ok t ->
                    match Map.tryFind name currentEnv with
                    | None -> typeError (sprintf "assignment to unbound variable '%s'" name)
                    | Some binding ->
                        if not binding.Mutable then
                            typeError (sprintf "cannot assign to immutable variable '%s'" name)
                        elif not (compatible t binding.Type) then
                            typeError (sprintf "assignment type does not match type of '%s'" name)
                        else
                            go currentEnv rest TUnit
            | SExpr (e, terminated) ->
                match checkExpr currentEnv e with
                | Error err -> Error err
                | Ok t -> go currentEnv rest (if terminated then TUnit else t)
    go env stmts TUnit

let check (stmts: Stmt list) : Result<unit, MiniFluxError> =
    try
        match checkStmtSeq Map.empty stmts with
        | Ok _ -> Ok ()
        | Error (TypeError _ as err) -> Error err
        | Error _ -> typeError "type error"
    with
    | ex -> Error (TypeError (sprintf "type error: %s" ex.Message))

let checkProgram = check
