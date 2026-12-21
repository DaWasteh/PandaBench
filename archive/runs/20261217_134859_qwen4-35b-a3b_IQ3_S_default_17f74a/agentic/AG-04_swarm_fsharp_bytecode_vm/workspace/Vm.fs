module MiniFlux.Vm

open MiniFlux.CoreTypes

(* ---------- Internal runtime machinery ---------- *)

(* A closure captures the defining environment. Environments are immutable
   chains of scope maps; Cells are mutable so assignment is visible through
   closures (lexical scoping by reference). *)
type Cell = { mutable Value : WrV }

and WrV =
    | RVInt of int64
    | RVBool of bool
    | RVStr of string
    | RVUnit
    | RVFunc of Env * (string * TypeExpr) list * Block

and Env = Map<string, Cell> list

type Gas = { mutable Remaining : int }

let private envLookup (env: Env) (name: string) : Cell option =
    let rec go = function
        | [] -> None
        | m :: rest ->
            match Map.tryFind name m with
            | Some c -> Some c
            | None -> go rest
    go env

let private envBind (env: Env) (name: string) (cell: Cell) : Env =
    match env with
    | head :: tail -> Map.add name cell head :: tail
    | [] -> [ Map.empty.Add(name, cell) ]

let private envExtend (env: Env) : Env = Map.empty :: env

let private tick (g: Gas) : Result<unit, MiniFluxError> =
    if g.Remaining <= 0 then Error OutOfGas
    else
        g.Remaining <- g.Remaining - 1
        Ok ()

let private toValue (v: WrV) : Result<Value, MiniFluxError> =
    match v with
    | RVInt n -> Ok (VInt n)
    | RVBool b -> Ok (VBool b)
    | RVStr s -> Ok (VStr s)
    | RVUnit -> Ok VUnit
    | RVFunc _ -> Error (RuntimeError "functions are not first-class values here")

(* ---------- Evaluation ---------- *)

let rec private evalBlock (g: Gas) (env: Env) (stmts: Block) : Result<WrV, MiniFluxError> =
    result {
        let! () = tick g
        let mutable scope = env
        let mutable last = RVUnit
        for st in stmts do
            match st with
            | SLet (name, ex) ->
                let! v = evalExpr g scope ex
                scope <- envBind scope name { Value = v }
                last <- RVUnit
            | SVar (name, ex) ->
                let! v = evalExpr g scope ex
                scope <- envBind scope name { Value = v }
                last <- RVUnit
            | SAssign (name, ex) ->
                let! v = evalExpr g scope ex
                match envLookup scope name with
                | None ->
                    return! Error (RuntimeError (sprintf "cannot assign to undefined variable '%s'" name))
                | Some cell ->
                    cell.Value <- v
                    last <- RVUnit
            | SExpr e ->
                let! v = evalExpr g scope e
                last <- v
        return last
    }

and private evalArgs (g: Gas) (env: Env) (exns: Expr list) : Result<WrV list, MiniFluxError> =
    let rec loop acc rest =
        result {
            match rest with
            | [] -> return List.rev acc
            | e :: es ->
                let! () = tick g
                let! v = evalExpr g env e
                return! loop (v :: acc) es
        }
    loop [] exns

and private evalBinOp (g: Gas) (op: string) (lv: WrV) (rv: WrV) : Result<WrV, MiniFluxError> =
    (* Note: division/modulo by zero is rejected by the caller (evalExpr). *)
    match op with
    | "+" ->
        match lv, rv with
        | RVInt a, RVInt b -> Ok (RVInt (a + b))
        | RVStr a, RVStr b -> Ok (RVStr (a + b))
        | _ -> Error (RuntimeError (sprintf "operator '+' not supported for %s and %s" (descOf lv) (descOf rv)))
    | "-" ->
        match lv, rv with
        | RVInt a, RVInt b -> Ok (RVInt (a - b))
        | _ -> Error (RuntimeError (sprintf "operator '-' not supported for %s and %s" (descOf lv) (descOf rv)))
    | "*" ->
        match lv, rv with
        | RVInt a, RVInt b -> Ok (RVInt (a * b))
        | _ -> Error (RuntimeError (sprintf "operator '*' not supported for %s and %s" (descOf lv) (descOf rv)))
    | "/" ->
        match lv, rv with
        | RVInt a, RVInt b -> Ok (RVInt (a / b))
        | _ -> Error (RuntimeError (sprintf "operator '/' not supported for %s and %s" (descOf lv) (descOf rv)))
    | "%" ->
        match lv, rv with
        | RVInt a, RVInt b -> Ok (RVInt (a % b))
        | _ -> Error (RuntimeError (sprintf "operator '%%' not supported for %s and %s" (descOf lv) (descOf rv)))
    | "==" -> Ok (RVBool (wrEq lv rv))
    | "!=" -> Ok (RVBool (not (wrEq lv rv)))
    | "<" | "<=" | ">" | ">=" ->
        let cmp =
            match lv, rv with
            | RVInt a, RVInt b -> Some (compare a b)
            | RVStr a, RVStr b -> Some (compare a b)
            | _ -> None
        match cmp with
        | None -> Error (RuntimeError (sprintf "operator '%s' not supported for %s and %s" op (descOf lv) (descOf rv)))
        | Some c ->
            let b =
                match op with
                | "<" -> c < 0
                | "<=" -> c <= 0
                | ">" -> c > 0
                | _ -> c >= 0
            Ok (RVBool b)
    | "&&" ->
        match lv, rv with
        | RVBool a, RVBool b -> Ok (RVBool (a && b))
        | _ -> Error (RuntimeError (sprintf "operator '&&' not supported for %s and %s" (descOf lv) (descOf rv)))
    | "||" ->
        match lv, rv with
        | RVBool a, RVBool b -> Ok (RVBool (a || b))
        | _ -> Error (RuntimeError (sprintf "operator '||' not supported for %s and %s" (descOf lv) (descOf rv)))
    | other -> Error (RuntimeError (sprintf "unknown operator '%s'" other))

and private wrEq (a: WrV) (b: WrV) : bool =
    match a, b with
    | RVInt x, RVInt y -> x = y
    | RVBool x, RVBool y -> x = y
    | RVStr x, RVStr y -> x = y
    | RVUnit, RVUnit -> true
    | _ -> false

and private descOf (v: WrV) : string =
    match v with
    | RVInt _ -> "int"
    | RVBool _ -> "bool"
    | RVStr _ -> "str"
    | RVUnit -> "unit"
    | RVFunc _ -> "function"

and private evalExpr (g: Gas) (env: Env) (e: Expr) : Result<WrV, MiniFluxError> =
    result {
        let! () = tick g
        match e with
        | EInt n -> return RVInt n
        | EBool b -> return RVBool b
        | EStr s -> return RVStr s
        | EVar name ->
            match envLookup env name with
            | None -> return! Error (RuntimeError (sprintf "undefined variable '%s'" name))
            | Some cell -> return cell.Value
        | EBin (op, l, r) ->
            let! lv = evalExpr g env l
            let! rv = evalExpr g env r
            match op with
            | "/" | "%" ->
                match rv with
                | RVInt 0L -> return! Error (RuntimeError "division by zero")
                | _ -> return! evalBinOp g op lv rv
            | _ -> return! evalBinOp g op lv rv
        | EUn (op, operand) ->
            let! v = evalExpr g env operand
            match op, v with
            | "!", RVBool b -> return RVBool (not b)
            | "-", RVInt n -> return RVInt (-n)
            | _ -> return! Error (RuntimeError (sprintf "operator '%s' not supported for %s" op (descOf v)))
        | ECall (callee, args) ->
            let! cv = evalExpr g env callee
            match cv with
            | RVFunc (cenv, params, body) ->
                let! vals = evalArgs g env args
                if List.length vals <> List.length params then
                    return! Error (RuntimeError "wrong number of arguments")
                let benv =
                    (envExtend cenv, List.zip params vals)
                    ||> List.fold (fun sc (p, v) -> envBind sc (fst p) { Value = v })
                return! evalBlock g benv body
            | _ -> return! Error (RuntimeError "not callable")
        | EFun (nameOpt, params, _ret, body) ->
            match nameOpt with
            | Some name ->
                (* Bind the name to a placeholder cell BEFORE evaluating the
                   closure so the body can recurse; fill the cell afterwards. *)
                let cell = { Value = RVUnit }
                let renv = envBind env name cell
                cell.Value <- RVFunc (renv, params, body)
                return RVFunc (renv, params, body)
            | None -> return RVFunc (env, params, body)
        | EIf (cond, thenBlk, elseBlk) ->
            let! cv = evalExpr g env cond
            match cv with
            | RVBool false ->
                match elseBlk with
                | Some b -> return! evalBlock g env b
                | None -> return RVUnit
            | RVBool true -> return! evalBlock g env thenBlk
            | _ -> return! Error (RuntimeError "if condition must be bool")
        | EWhile (cond, body) ->
            let mutable running = true
            while running do
                let! () = tick g (* one iteration costs gas; bounded loop => no hang *)
                let! cv = evalExpr g env cond
                match cv with
                | RVBool true ->
                    let! _ = evalBlock g env body
                    ()
                | RVBool false -> running <- false
                | _ -> return! Error (RuntimeError "while condition must be bool")
            return RVUnit
        | EBlock stmts ->
            let inner = envExtend env
            return! evalBlock g inner stmts
    }

(* ---------- Public entry point ---------- *)

let run (maxSteps: int) (block: Block) : Result<Value, MiniFluxError> =
    if maxSteps <= 0 then Error OutOfGas
    else
        let g = { Remaining = maxSteps }
        match evalBlock g [] block with
        | Error err -> Error err
        | Ok v -> toValue v