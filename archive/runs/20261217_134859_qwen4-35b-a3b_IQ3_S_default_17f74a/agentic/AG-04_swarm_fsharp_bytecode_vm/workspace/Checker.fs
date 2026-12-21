module MiniFlux.Checker

open MiniFlux.CoreTypes

(* ============================================================
   MiniFlux static type & scope checker.

   Runs before execution: every branch (including dead ones)
   is type-checked so type errors are caught statically.
   ============================================================ *)

(* ---------- Internal type representation ---------- *)
type Ty =
    | TInt
    | TBool
    | TStr
    | TUnit
    | TFun of Ty list * Ty

(* ---------- Environment ---------- *)
(* name -> (type, isMutable). Nested scopes are modelled as maps;
   blocks/functions chain a new (empty) scope on top, lookup walks
   outer scopes first, binding shadows inner bindings. *)
type Env = Map<string, Ty * bool>

let private emptyEnv : Env = Map.empty

let private lookup (env: Env) (name: string) =
    match Map.tryFind name env with
    | Some entry -> Some entry
    | None -> None

let private bind (mutableFlag: bool) (ty: Ty) (name: string) (env: Env) : Env =
    Map.add name (ty, mutableFlag) env

(* ---------- TypeExpr -> Ty ---------- *)
let rec private mapTypeExpr (t: TypeExpr) : Result<Ty, MiniFluxError> =
    match t with
    | TBase "int" -> Ok TInt
    | TBase "bool" -> Ok TBool
    | TBase "str" -> Ok TStr
    | TBase "unit" -> Ok TUnit
    | TBase other -> Error (TypeError (sprintf "unknown type '%s'" other))
    | TFun (params, ret) ->
        result {
            let! ps = List.traverseM (fun p -> mapTypeExpr p) params
            let! r = mapTypeExpr ret
            return TFun (ps, r)
        }

(* ---------- Inference ---------- *)
let rec private infer (expr: Expr) (env: Env) : Result<Ty, MiniFluxError> =
    match expr with
    | EInt _ -> Ok TInt
    | EBool _ -> Ok TBool
    | EStr _ -> Ok TStr
    | EVar name ->
        match lookup env name with
        | Some (ty, _) -> Ok ty
        | None -> Error (TypeError (sprintf "unbound variable '%s'" name))
    | EBin (op, left, right) ->
        result {
            let! tl = infer left env
            let! tr = infer right env
            match op with
            | "||" | "&&" ->
                if tl = TBool && tr = TBool then TBool
                else
                    return!
                        Error
                            (TypeError
                                (sprintf "operator '%s' requires bool operands, got %s and %s"
                                     op (tyName tl) (tyName tr)))
            | "==" | "!=" ->
                if isComparable tl && isComparable tr && tl = tr then TBool
                else
                    return!
                        Error (TypeError (sprintf "cannot compare %s and %s" (tyName tl) (tyName tr)))
            | "<" | "<=" | ">" | ">=" ->
                if tl = TInt && tr = TInt then TBool
                else
                    return!
                        Error
                            (TypeError
                                (sprintf "operator '%s' requires int operands, got %s and %s"
                                     op (tyName tl) (tyName tr)))
            | "+" ->
                if tl = TInt && tr = TInt then TInt
                elif tl = TStr && tr = TStr then TStr
                else
                    return!
                        Error (TypeError (sprintf "cannot apply '+' to %s and %s" (tyName tl) (tyName tr)))
            | "-" | "*" | "/" | "%" ->
                if tl = TInt && tr = TInt then TInt
                else
                    return!
                        Error
                            (TypeError
                                (sprintf "operator '%s' requires int operands, got %s and %s"
                                     op (tyName tl) (tyName tr)))
            | other ->
                return! Error (TypeError (sprintf "unknown binary operator '%s'" other))
        }
    | EUn (op, operand) ->
        result {
            let! t = infer operand env
            match op with
            | "-" ->
                if t = TInt then TInt
                else
                    return! Error (TypeError (sprintf "unary '-' requires int operand, got %s" (tyName t)))
            | "!" ->
                if t = TBool then TBool
                else
                    return! Error (TypeError (sprintf "unary '!' requires bool operand, got %s" (tyName t)))
            | other ->
                return! Error (TypeError (sprintf "unknown unary operator '%s'" other))
        }
    | ECall (callee, args) ->
        result {
            let! tc = infer callee env
            match tc with
            | TFun (paramTys, retTy) ->
                if List.length args <> List.length paramTys then
                    return!
                        Error
                            (TypeError
                                (sprintf "expected %d arguments, got %d"
                                     (List.length paramTys) (List.length args)))
                else
                    let! argTys = List.traverseM (fun a -> infer a env) args
                    let mutable mismatch : MiniFluxError option = None
                    for actual, expected in List.zip argTys paramTys do
                        if mismatch.IsNone && actual <> expected then
                            mismatch <-
                                Some
                                    (TypeError
                                        (sprintf "argument type mismatch: expected %s, got %s"
                                             (tyName expected) (tyName actual)))
                    match mismatch with
                    | Some err -> return! Error err
                    | None -> return retTy
            | other ->
                return! Error (TypeError (sprintf "trying to call a non-function value of type %s" (tyName other)))
        }
    | EFun (nameOpt, params, retOpt, body) ->
        result {
            (* Map parameter annotations, rejecting unknown base types. *)
            let! paramTys =
                List.traverseM
                    (fun (_, tExpr) -> mapTypeExpr tExpr)
                    params

            let paramNames = List.map fst params

            (* Resolve the declared return type (if any). *)
            let! declaredRet =
                match retOpt with
                | Some tExpr -> mapTypeExpr tExpr |> Result.map Some
                | None -> Ok None

            (* Inner scope: parameters are immutable. *)
            let innerEnv =
                (emptyEnv, List.zip paramNames paramTys)
                ||> List.fold (fun env (n, ty) -> bind false ty n env)

            (* Pre-bind the function's own name so recursion type-checks.
               For a declared return type the self type is exact; without a
               declaration we first assume unit and, if the body actually
               returns something else, re-infer once with the corrected
               self type. *)
            let innerEnvWithSelf (selfRet: Ty) =
                match nameOpt with
                | Some n -> bind false (TFun (paramTys, selfRet)) n innerEnv
                | None -> innerEnv

            let! bodyTy = inferBlock body (innerEnvWithSelf (defaultArg declaredRet TUnit))

            let! retTy =
                match declaredRet with
                | Some declared ->
                    if declared = bodyTy then Ok declared
                    else
                        Error
                            (TypeError
                                (sprintf "function %s return type mismatch: declared %s, body returns %s"
                                     (defaultArg nameOpt "<anonymous>")
                                     (tyName declared) (tyName bodyTy)))
                | None when bodyTy = TUnit ->
                    (* No recursion correction needed. *)
                    Ok TUnit
                | None ->
                    (* Body returned a non-unit type while self was assumed
                       unit-typed; re-check once with the corrected self type
                       so recursive calls type-check. *)
                    let! bodyTy2 = inferBlock body (innerEnvWithSelf bodyTy)
                    Ok bodyTy2

            return TFun (paramTys, retTy)
        }
    | EIf (cond, thenBlock, elseBlock) ->
        result {
            let! tc = infer cond env
            if tc <> TBool then
                return! Error (TypeError "if condition must be bool")
            let! tThen = inferBlock thenBlock env
            match elseBlock with
            | None -> return TUnit
            | Some eb ->
                let! tElse = inferBlock eb env
                if tThen = tElse then return tThen
                else
                    return!
                        Error
                            (TypeError
                                (sprintf "if branches have incompatible types (%s and %s)"
                                     (tyName tThen) (tyName tElse)))
        }
    | EWhile (cond, body) ->
        result {
            let! tc = infer cond env
            if tc <> TBool then
                return! Error (TypeError "while condition must be bool")
            let! _ = inferBlock body env
            return TUnit
        }
    | EBlock blk -> inferBlock blk env

and private isComparable (ty: Ty) =
    match ty with
    | TInt | TBool | TStr -> true
    | _ -> false

and private tyName (ty: Ty) : string =
    match ty with
    | TInt -> "int"
    | TBool -> "bool"
    | TStr -> "str"
    | TUnit -> "unit"
    | TFun _ -> "function"

(* ---------- Statement / block checking ---------- *)
(* Returns (block value type, final environment). The value type is the
   type of the last SExpr in the block, or TUnit for empty/non-expression
   blocks. The environment threads through scopes sequentially. *)
and private inferBlock (stmts: Block) (env: Env) : Result<Ty * Env, MiniFluxError> =
    let mutable result = Ok (TUnit, env)
    let mutable currentEnv = env
    for stmt in stmts do
        match result with
        | Error _ -> ()
        | Ok _ ->
            result <-
                match stmt with
                | SLet (name, value) ->
                    result {
                        let! tv = infer value currentEnv
                        return (TUnit, bind false tv name currentEnv)
                    }
                | SVar (name, value) ->
                    result {
                        let! tv = infer value currentEnv
                        return (TUnit, bind true tv name currentEnv)
                    }
                | SAssign (name, value) ->
                    result {
                        let! tv = infer value currentEnv
                        match lookup currentEnv name with
                        | None ->
                            return! Error (TypeError (sprintf "assignment to undefined variable '%s'" name))
                        | Some (storedTy, isMut) ->
                            if not isMut then
                                return! Error (TypeError (sprintf "cannot assign to immutable variable '%s'" name))
                            if tv <> storedTy then
                                return!
                                    Error
                                        (TypeError
                                            (sprintf "cannot assign %s to variable '%s' of type %s"
                                                 (tyName tv) name (tyName storedTy)))
                            else
                                (* Assignment does not change scope. *)
                                return (TUnit, currentEnv)
                    }
                | SExpr expr ->
                    result {
                        let! te = infer expr currentEnv
                        let env' =
                            match expr with
                            | EFun (Some name, _, _, _) ->
                                (* Infer produced the full function type via a
                                   dummy self-binding; recompute cleanly by
                                   looking at the inferred type directly. *)
                                bind false te name currentEnv
                            | _ -> currentEnv
                        return (te, env')
                    }
    match result with
    | Ok (ty, env') -> Ok (ty, env')
    | Error e -> Error e

(* ---------- Public API ---------- *)

/// Statically type-checks a program block. Catches all type and scope
/// errors (including in dead branches) before execution.
let check (block: Block) : Result<unit, MiniFluxError> =
    match inferBlock block emptyEnv with
    | Ok _ -> Ok ()
    | Error e -> Error e