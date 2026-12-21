module MiniFlux.Parser

open MiniFlux.CoreTypes

(* ============================================================
   Recursive-descent parser for MiniFlux.

   A mutable cursor (State) walks an immutable token array.
   Every failure is surfaced as Error (ParseError "...") via
   Result; no exceptions ever escape this module.
   ============================================================ *)

type private State = { Tokens : Token array; mutable Pos : int }

(* ---------------- low-level helpers ---------------- *)

let private peek (st : State) =
    if st.Pos < st.Tokens.Length then Some st.Tokens.[st.Pos].TT else None

let private peekAt (st : State) (offset : int) =
    let i = st.Pos + offset
    if i < st.Tokens.Length then Some st.Tokens.[i].TT else None

let private peekIs (st : State) (tt : TokenType) = peek st = Some tt

let private bump (st : State) = st.Pos <- st.Pos + 1

let private fail (st : State) (msg : string) =
    Error (ParseError (sprintf "%s (at position %d)" msg st.Pos))

let private expect (st : State) (tt : TokenType) (what : string) =
    match peek st with
    | Some t when t = tt -> bump st; Ok ()
    | Some _ -> fail st (sprintf "expected %s" what)
    | None -> fail st (sprintf "expected %s but reached end of input" what)

let private expectIdent (st : State) (what : string) =
    match peek st with
    | Some (TIdent name) -> bump st; Ok name
    | Some _ -> fail st (sprintf "expected %s" what)
    | None -> fail st (sprintf "expected %s but reached end of input" what)

(* ---------------- type expressions ---------------- *)

let private parseType (st : State) : Result<TypeExpr, MiniFluxError> =
    match peek st with
    | Some (TIdent name) ->
        bump st
        Ok (TBase name)
    | Some TFn ->
        result {
            // In type position, 'fn' must be followed by '('.
            let! () = expect st TFn "'fn'"
            let! () = expect st TLParen "'(' after 'fn' in type position"
            let! params =
                if peekIs st TRParen then
                    bump st
                    Ok []
                else
                    let rec loop acc =
                        result {
                            let! t = parseType st
                            let acc = t :: acc
                            if peekIs st TComma then
                                bump st
                                return! loop acc
                            else
                                return List.rev acc
                        }
                    loop []
            let! () = expect st TArrow "'->' in function type"
            let! ret = parseType st
            return TFun (params, ret)
        }
    | Some _ -> fail st "expected a type (int, bool, str, unit, or fn(...) -> T)"
    | None -> fail st "expected a type but reached end of input"

let private parseParams (st : State) : Result<(string * TypeExpr) list, MiniFluxError> =
    let rec loop acc =
        result {
            if peekIs st TRParen then
                return List.rev acc
            else
                let! name = expectIdent st "parameter name"
                let! () = expect st TColon "':' after parameter name"
                let! t = parseType st
                let acc = (name, t) :: acc
                if peekIs st TComma then
                    bump st
                    return! loop acc
                else
                    return List.rev acc
        }
    loop []

(* ---------------- binary operator tables ---------------- *)

let private orOp = function
    | TOrOr -> Some "||"
    | _ -> None

let private andOp = function
    | TAndAnd -> Some "&&"
    | _ -> None

let private cmpOp = function
    | TEq -> Some "=="
    | TNotEq -> Some "!="
    | TLess -> Some "<"
    | TLessEq -> Some "<="
    | TGreater -> Some ">"
    | TGreaterEq -> Some ">="
    | _ -> None

let private addOp = function
    | TPlus -> Some "+"
    | TMinus -> Some "-"
    | _ -> None

let private mulOp = function
    | TStar -> Some "*"
    | TSlash -> Some "/"
    | TPercent -> Some "%"
    | _ -> None

(* Parse a left-associative chain of binary operators at one precedence level. *)
let private parseBinLevel
    (st : State)
    (next : State -> Result<Expr, MiniFluxError>)
    (opOf : TokenType -> string option)
    : Result<Expr, MiniFluxError> =
    let rec loop lhs =
        match peek st with
        | Some t ->
            match opOf t with
            | Some op ->
                bump st
                match next st with
                | Error e -> Error e
                | Ok rhs -> loop (EBin (op, lhs, rhs))
            | None -> Ok lhs
        | None -> Ok lhs
    match next st with
    | Error e -> Error e
    | Ok lhs -> loop lhs

(* ---------------- expressions / blocks / statements (mutually recursive) ---------------- *)

let rec private parseExpr (st : State) : Result<Expr, MiniFluxError> =
    parseOr st

and private parseOr (st : State) : Result<Expr, MiniFluxError> =
    parseBinLevel st parseAnd orOp

and private parseAnd (st : State) : Result<Expr, MiniFluxError> =
    parseBinLevel st parseCmp andOp

and private parseCmp (st : State) : Result<Expr, MiniFluxError> =
    parseBinLevel st parseAdd cmpOp

and private parseAdd (st : State) : Result<Expr, MiniFluxError> =
    parseBinLevel st parseMul addOp

and private parseMul (st : State) : Result<Expr, MiniFluxError> =
    parseBinLevel st parseUnary mulOp

and private parseUnary (st : State) : Result<Expr, MiniFluxError> =
    match peek st with
    | Some TMinus ->
        bump st
        let! e = parseUnary st
        Ok (EUn ("-", e))
    | Some TNot ->
        bump st
        let! e = parseUnary st
        Ok (EUn ("!", e))
    | _ -> parsePostfix st

and private parsePostfix (st : State) : Result<Expr, MiniFluxError> =
    result {
        let! callee = parseAtom st
        // Chained calls: f(a)(b) == ECall(ECall(f, [a]), [b])
        let rec loop callee =
            result {
                if peekIs st TLParen then
                    bump st
                    let! args =
                        if peekIs st TRParen then
                            Ok []
                        else
                            let rec argsLoop acc =
                                result {
                                    let! e = parseExpr st
                                    let acc = e :: acc
                                    if peekIs st TComma then
                                        bump st
                                        return! argsLoop acc
                                    else
                                        return acc
                                }
                            argsLoop []
                    let! () = expect st TRParen "')' after call arguments"
                    return! loop (ECall (callee, args))
                else
                    return callee
            }
        return! loop callee
    }

and private parseAtom (st : State) : Result<Expr, MiniFluxError> =
    match peek st with
    | Some (TIntLit v) -> bump st; Ok (EInt v)
    | Some (TBoolLit b) -> bump st; Ok (EBool b)
    | Some (TStrLit s) -> bump st; Ok (EStr s)
    | Some (TIdent name) -> bump st; Ok (EVar name)
    | Some TLParen ->
        result {
            let! () = expect st TLParen "'('"
            let! e = parseExpr st
            let! () = expect st TRParen "')'"
            return e
        }
    | Some TLBrace ->
        let! body = parseBlock st
        Ok (EBlock body)
    | Some TIf ->
        result {
            let! () = expect st TIf "'if'"
            let! cond = parseExpr st
            let! thenBlock = parseBlock st
            let! elseBlock =
                if peekIs st TElse then
                    bump st
                    let! elseBody = parseBlock st
                    Ok (Some elseBody)
                else
                    Ok None
            return EIf (cond, thenBlock, elseBlock)
        }
    | Some TWhile ->
        result {
            let! () = expect st TWhile "'while'"
            let! cond = parseExpr st
            let! body = parseBlock st
            return EWhile (cond, body)
        }
    | Some TFn ->
        result {
            let! () = expect st TFn "'fn'"
            let name =
                match peek st with
                | Some (TIdent n) -> bump st; Some n
                | _ -> None
            let! () = expect st TLParen "'('"
            let! ps = parseParams st
            let! () = expect st TRParen "')'"
            let! ret =
                if peekIs st TArrow then
                    bump st
                    let! t = parseType st
                    Ok (Some t)
                else
                    Ok None
            let! body = parseBlock st
            return EFun (name, ps, ret, body)
        }
    | Some TEOI -> fail st "unexpected end of input in expression"
    | Some t -> fail st (sprintf "unexpected token %A in expression" t)
    | None -> fail st "unexpected end of input in expression"

and private parseBlock (st : State) : Result<Block, MiniFluxError> =
    result {
        let! () = expect st TLBrace "'{'"
        let stmts = ref []
        let mutable done = false
        while not done do
            match peek st with
            | Some TRBrace ->
                bump st
                done <- true
            | None ->
                return! fail st "unterminated block: expected '}'"
            | Some TEOI ->
                return! fail st "unterminated block: expected '}' before end of input"
            | _ ->
                let! s = parseStatement st
                stmts := s :: !stmts
                // ';' separators are optional after expression statements.
                if peekIs st TSemi then bump st
        return List.rev !stmts
    }

and private parseStatement (st : State) : Result<Stmt, MiniFluxError> =
    match peek st with
    | Some TLet ->
        result {
            let! () = expect st TLet "'let'"
            let! name = expectIdent st "identifier after 'let'"
            let! () = expect st TAssign "'=' in 'let' declaration"
            let! e = parseExpr st
            let! () = expect st TSemi "';' after 'let' declaration"
            return SLet (name, e)
        }
    | Some TVar ->
        result {
            let! () = expect st TVar "'var'"
            let! name = expectIdent st "identifier after 'var'"
            let! () = expect st TAssign "'=' in 'var' declaration"
            let! e = parseExpr st
            let! () = expect st TSemi "';' after 'var' declaration"
            return SVar (name, e)
        }
    | Some (TIdent name) ->
        if peekAt st 1 = Some TAssign then
            // Assignment: ident = expr;  (semicolon required)
            result {
                bump st
                let! () = expect st TAssign "'=' in assignment"
                let! e = parseExpr st
                let! () = expect st TSemi "';' after assignment"
                return SAssign (name, e)
            }
        else
            let! e = parseExpr st
            Ok (SExpr e)
    | Some TEOI -> fail st "unexpected end of input: expected a statement"
    | Some _ ->
        let! e = parseExpr st
        Ok (SExpr e)
    | None -> fail st "unexpected end of input: expected a statement"

let rec private parseProgramLoop (st : State) (stmts : Stmt list ref) : Result<unit, MiniFluxError> =
    match peek st with
    | Some TEOI -> Ok ()
    | None -> fail st "missing end of input marker"
    | _ ->
        match parseStatement st with
        | Error e -> Error e
        | Ok s ->
            stmts := s :: !stmts
            if peekIs st TSemi then bump st
            parseProgramLoop st stmts

(* ---------------- public entry point ---------------- *)

/// Parse a whole token list as a top-level program.
/// Empty program (just TEOI) yields Ok []. Missing TEOI or any
/// trailing garbage yields Error (ParseError "...").
let parse (tokens : Token list) : Result<Block, MiniFluxError> =
    let st = { Tokens = Array.ofList tokens; Pos = 0 }
    let stmts = ref []
    match parseProgramLoop st stmts with
    | Error e -> Error e
    | Ok () ->
        match expect st TEOI "end of input" with
        | Error e -> Error e
        | Ok () -> Ok (List.rev !stmts)