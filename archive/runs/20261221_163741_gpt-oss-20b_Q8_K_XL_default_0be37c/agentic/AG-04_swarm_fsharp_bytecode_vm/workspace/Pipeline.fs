module MiniFlux.Pipeline

open MiniFlux.CoreTypes
open System

// -------------------- Lexer ---------------------------------
let private isAlpha c = Char.IsLetter(c) || c = '_'
let private isDigit c = Char.IsDigit(c)
let private isAlphaNum c = isAlpha c || isDigit c

let private escapeChar (c:string) : string =
    match c with
    | "\\n" -> "\n"
    | "\\t" -> "\t"
    | "\\r" -> "\r"
    | "\\\\" -> "\\"
    | "\\\"" -> "\""
    | _ -> c

let private tokenize (src:string) : Result<Token list, MiniFluxError> =
    let rec aux i acc =
        if i >= src.Length then
            Ok (List.rev (TEOF :: acc))
        else
            let c = src.[i]
            match c with
            | ' ' | '\t' | '\r' | '\n' -> aux (i+1) acc
            | '/' when i+1 < src.Length && src.[i+1] = '/' -> // comment until end of line
                let j = src.IndexOf("\n", i)
                let next = if j = -1 then src.Length else j
                aux next acc
            | '"' ->
                // string literal
                let rec readStr j sb =
                    if j >= src.Length then
                        Error (ParseError "Unterminated string literal")
                    else
                        let ch = src.[j]
                        if ch = '"' then
                            Ok (sb.ToString(), j+1)
                        else if ch = '\\' then
                            if j+1 >= src.Length then
                                Error (ParseError "Unterminated escape in string")
                            else
                                let esc = src.[j+1]
                                let escStr = escapeChar (string esc)
                                readStr (j+2) (sb.Append(escStr))
                        else
                            readStr (j+1) (sb.Append(ch))
                match readStr (i+1) (System.Text.StringBuilder()) with
                | Ok (s, next) -> aux next (TString s :: acc)
                | Error e -> Error e
            | c when isDigit c ->
                let rec readNum j sb =
                    if j < src.Length && isDigit src.[j] then
                        readNum (j+1) (sb.Append(src.[j]))
                    else
                        Ok (Int64.Parse(sb.ToString()), j)
                match readNum i (System.Text.StringBuilder()) with
                | Ok (num, next) -> aux next (TInt num :: acc)
                | Error e -> Error (ParseError (sprintf "Invalid number at %d" i))
            | c when isAlpha c ->
                let rec readIdent j sb =
                    if j < src.Length && isAlphaNum src.[j] then
                        readIdent (j+1) (sb.Append(src.[j]))
                    else
                        Ok (sb.ToString(), j)
                match readIdent i (System.Text.StringBuilder()) with
                | Ok (id, next) ->
                    let kw = Set.ofList ["fn";"let";"var";"if";"else";"while";"true";"false";"int";"bool";"str";"unit";"->";":";";"=";"{";"}";"(";")";",";"<";"<=";">";">=";"==";"!=";"&&";"||";"+";"-";"*";"/";"%";"!";"\""
                    if Set.contains id kw then TKeyword id :: acc
                    else TIdent id :: acc
                | Error e -> Error (ParseError (sprintf "Invalid identifier at %d" i))
            | c when "<>=!&|+*/%".Contains(c) ->
                // operators (possibly two-char)
                let two = if i+1 < src.Length then string [|c; src.[i+1]|] else string [|c|]
                let op = if two.Length = 2 && Set.contains two (Set.ofList ["==";"!=";"<=";">=";"&&";"||"]) then two else string [|c|]
                let next = i + op.Length
                aux next (TOperator op :: acc)
            | c ->
                if "{}();:".Contains(c) then
                    aux (i+1) (TSymbol c :: acc)
                else
                    Error (ParseError (sprintf "Unexpected character %c at %d" c i))
    aux 0 []

// -------------------- Parser ---------------------------------
// Forward declarations
let rec parseProgram (tokens:Token list) : Result<Stmt list, MiniFluxError> =
    let rec aux ts acc =
        match ts with
        | TEOF :: rest -> Ok (List.rev acc)
        | TSymbol ';' :: rest -> aux rest acc
        | _ ->
            match parseStmt ts with
            | Ok (stmt, rest) -> aux rest (stmt :: acc)
            | Error e -> Error e
    aux tokens []

and parseStmt (tokens:Token list) : Result<Stmt * Token list, MiniFluxError> =
    match tokens with
    | TKeyword "fn" :: rest -> parseFunDef rest
    | TKeyword "let" :: rest -> parseLet rest true
    | TKeyword "var" :: rest -> parseLet rest false
    | TKeyword "if" :: rest -> parseIf rest
    | TKeyword "while" :: rest -> parseWhile rest
    | TSymbol '{' :: rest -> parseBlock rest
    | _ ->
        match parseExpr tokens with
        | Ok (e, rest) -> Ok (SExpr e, rest)
        | Error e -> Error e

and parseFunDef (tokens:Token list) : Result<Stmt * Token list, MiniFluxError> =
    // fn name(params) -> ret { body }
    match tokens with
    | TIdent name :: rest ->
        // params
        let rec parseParams ts acc =
            match ts with
            | TSymbol ')' :: rest -> Ok (List.rev acc, rest)
            | TIdent p :: TSymbol ':' :: rest ->
                // type
                match parseType rest with
                | Ok (t, rest') ->
                    // consume optional comma
                    let rest'' = match rest' with
                                 | TSymbol ',' :: r -> r
                                 | _ -> rest'
                    parseParams rest'' ((p, t) :: acc)
                | Error e -> Error e
            | _ -> Error (ParseError "Expected parameter or ')' in function definition")
        match tokens with
        | TSymbol '(' :: rest ->
            match parseParams rest [] with
            | Ok (params, rest') ->
                // return type
                match tokensWithKeyword rest' "->" with
                | Ok (rest'') ->
                    match parseType rest'' with
                    | Ok (retType, rest''') ->
                        // body block
                        match tokensWithKeyword rest''' "{" with
                        | Ok (rest'''') ->
                            match parseBlock rest'''' with
                            | Ok (SBlock stmts, rest'''') ->
                                Ok (SFunDef (name, params, retType, SBlock stmts), rest'''')
                            | Error e -> Error e
                        | Error e -> Error e
                    | Error e -> Error e
                | Error e -> Error e
            | Error e -> Error e
        | _ -> Error (ParseError "Expected '(' after function name")
    | _ -> Error (ParseError "Expected function name after 'fn'")

and parseType (tokens:Token list) : Result<TypeExpr * Token list, MiniFluxError> =
    match tokens with
    | TKeyword "int" :: rest -> Ok (TInt, rest)
    | TKeyword "bool" :: rest -> Ok (TBool, rest)
    | TKeyword "str" :: rest -> Ok (TString, rest)
    | TKeyword "unit" :: rest -> Ok (TUnit, rest)
    | _ -> Error (ParseError "Unknown type")

and tokensWithKeyword (tokens:Token list) (kw:string) : Result<Token list, MiniFluxError> =
    match tokens with
    | TKeyword w :: rest when w = kw -> Ok rest
    | _ -> Error (ParseError (sprintf "Expected keyword %s" kw))

and parseLet (tokens:Token list) (isLet:bool) : Result<Stmt * Token list, MiniFluxError> =
    // let/var name = expr;
    match tokens with
    | TIdent name :: TOperator "=" :: rest ->
        match parseExpr rest with
        | Ok (e, rest') ->
            // consume optional ';'
            let rest'' = match rest' with
                         | TSymbol ';' :: r -> r
                         | _ -> rest'
            let stmt = if isLet then SLet (name, e) else SVar (name, e)
            Ok (stmt, rest'')
        | Error e -> Error e
    | _ -> Error (ParseError "Expected variable name after let/var")

and parseIf (tokens:Token list) : Result<Stmt * Token list, MiniFluxError> =
    // if cond { then } else { else }
    match parseExpr tokens with
    | Ok (cond, rest) ->
        match tokensWithKeyword rest "{" with
        | Ok (rest') ->
            match parseBlock rest' with
            | Ok (thenBlock, rest'') ->
                let rest''' = match rest'' with
                              | TKeyword "else" :: rest'''' -> rest''''
                              | _ -> rest''
                let elseOpt = if rest''' |> List.exists (function TKeyword "else" -> true | _ -> false) then
                               match parseBlock rest''' with
                               | Ok (elseBlock, rest'''') -> Some elseBlock, rest'''')
                               | None, rest'''
                let stmt = SIf (cond, thenBlock, elseOpt)
                Ok (stmt, rest'''')
            | Error e -> Error e
        | Error e -> Error e
    | Error e -> Error e

and parseWhile (tokens:Token list) : Result<Stmt * Token list, MiniFluxError> =
    match parseExpr tokens with
    | Ok (cond, rest) ->
        match tokensWithKeyword rest "{" with
        | Ok (rest') ->
            match parseBlock rest' with
            | Ok (body, rest'') -> Ok (SWhile (cond, body), rest'')
            | Error e -> Error e
        | Error e -> Error e
    | Error e -> Error e

and parseBlock (tokens:Token list) : Result<Stmt * Token list, MiniFluxError> =
    // expects '{' already consumed
    let rec aux ts acc =
        match ts with
        | TSymbol '}' :: rest -> Ok (SBlock (List.rev acc), rest)
        | TSymbol ';' :: rest -> aux rest acc
        | _ ->
            match parseStmt ts with
            | Ok (stmt, rest) -> aux rest (stmt :: acc)
            | Error e -> Error e
    aux tokens []

and parseExpr (tokens:Token list) : Result<Expr * Token list, MiniFluxError> =
    parseExprOr(tokens)

and parseExprOr (tokens:Token list) : Result<Expr * Token list, MiniFluxError> =
    let rec loop acc ts =
        match ts with
        | TOperator "||" :: rest ->
            match parseExprAnd rest with
            | Ok (rhs, rest') -> loop (EBinOp("||", acc, rhs)) rest'
            | Error e -> Error e
        | _ -> Ok (acc, ts)
    match parseExprAnd tokens with
    | Ok (lhs, rest) -> loop lhs rest
    | Error e -> Error e

and parseExprAnd (tokens:Token list) : Result<Expr * Token list, MiniFluxError> =
    let rec loop acc ts =
        match ts with
        | TOperator "&&" :: rest ->
            match parseExprEquality rest with
            | Ok (rhs, rest') -> loop (EBinOp("&&", acc, rhs)) rest'
            | Error e -> Error e
        | _ -> Ok (acc, ts)
    match parseExprEquality tokens with
    | Ok (lhs, rest) -> loop lhs rest
    | Error e -> Error e

and parseExprEquality (tokens:Token list) : Result<Expr * Token list, MiniFluxError> =
    let rec loop acc ts =
        match ts with
        | TOperator op :: rest when op = "==" || op = "!=" ->
            match parseExprComparison rest with
            | Ok (rhs, rest') -> loop (EBinOp(op, acc, rhs)) rest'
            | Error e -> Error e
        | _ -> Ok (acc, ts)
    match parseExprComparison tokens with
    | Ok (lhs, rest) -> loop lhs rest
    | Error e -> Error e

and parseExprComparison (tokens:Token list) : Result<Expr * Token list, MiniFluxError> =
    let rec loop acc ts =
        match ts with
        | TOperator op :: rest when op = "<" || op = "<=" || op = ">" || op = ">=" ->
            match parseExprTerm rest with
            | Ok (rhs, rest') -> loop (EBinOp(op, acc, rhs)) rest'
            | Error e -> Error e
        | _ -> Ok (acc, ts)
    match parseExprTerm tokens with
    | Ok (lhs, rest) -> loop lhs rest
    | Error e -> Error e

and parseExprTerm (tokens:Token list) : Result<Expr * Token list, MiniFluxError> =
    let rec loop acc ts =
        match ts with
        | TOperator op :: rest when op = "+" || op = "-" ->
            match parseExprFactor rest with
            | Ok (rhs, rest') -> loop (EBinOp(op, acc, rhs)) rest'
            | Error e -> Error e
        | _ -> Ok (acc, ts)
    match parseExprFactor tokens with
    | Ok (lhs, rest) -> loop lhs rest
    | Error e -> Error e

and parseExprFactor (tokens:Token list) : Result<Expr * Token list, MiniFluxError> =
    let rec loop acc ts =
        match ts with
        | TOperator op :: rest when op = "*" || op = "/" || op = "%" ->
            match parseExprUnary rest with
            | Ok (rhs, rest') -> loop (EBinOp(op, acc, rhs)) rest'
            | Error e -> Error e
        | _ -> Ok (acc, ts)
    match parseExprUnary tokens with
    | Ok (lhs, rest) -> loop lhs rest
    | Error e -> Error e

and parseExprUnary (tokens:Token list) : Result<Expr * Token list, MiniFluxError> =
    match tokens with
    | TOperator op :: rest when op = "-" || op = "!" ->
        match parseExprUnary rest with
        | Ok (rhs, rest') -> Ok (EUniOp(op, rhs), rest')
        | Error e -> Error e
    | _ -> parseExprPrimary tokens

and parseExprPrimary (tokens:Token list) : Result<Expr * Token list, MiniFluxError> =
    match tokens with
    | TInt n :: rest -> Ok (EInt n, rest)
    | TBool b :: rest -> Ok (EBool b, rest)
    | TString s :: rest -> Ok (EStr s, rest)
    | TIdent id :: rest ->
        // function call or variable
        match rest with
        | TSymbol '(' :: rest' ->
            // parse args
            let rec parseArgs ts acc =
                match ts with
                | TSymbol ')' :: rest -> Ok (List.rev acc, rest)
                | _ ->
                    match parseExpr ts with
                    | Ok (arg, rest') ->
                        let rest'' = match rest' with
                                     | TSymbol ',' :: r -> r
                                     | _ -> rest'
                        parseArgs rest'' (arg :: acc)
                    | Error e -> Error e
            match parseArgs rest' [] with
            | Ok (args, rest'') -> Ok (ECall (EVar id, args), rest'')
            | Error e -> Error e
        | _ -> Ok (EVar id, rest)
    | TSymbol '(' :: rest ->
        match parseExpr rest with
        | Ok (e, rest') ->
            match rest' with
            | TSymbol ')' :: rest'' -> Ok (e, rest'')
            | _ -> Error (ParseError "Expected ')' after expression")
        | Error e -> Error e
    | TSymbol '{' :: rest ->
        // block expression
        match parseBlock rest with
        | Ok (SBlock stmts, rest') -> Ok (ECall (EVar "block", [EInt 0L]), rest') // placeholder
        | Error e -> Error e
    | _ -> Error (ParseError "Unexpected token in expression")

// -------------------- Type Checker ---------------------------------
// type environment: map var name -> TypeExpr
// function environment: map name -> (params types, return type)
let rec typeCheckStmt (env:Map<string,TypeExpr>) (funcs:Map<string,(string list * TypeExpr list * TypeExpr)>) (stmt:Stmt) : Result<unit, MiniFluxError> =
    match stmt with
    | SLet (name, e) ->
        let! t = typeCheckExpr env funcs e
        Ok ()
    | SVar (name, e) ->
        let! t = typeCheckExpr env funcs e
        Ok ()
    | SAssign (name, e) ->
        match env.TryFind name with
        | Some _ ->
            // variable must exist
            let! t = typeCheckExpr env funcs e
            Ok ()
        | None -> Error (TypeError (sprintf "Assign to undefined variable %s" name))
    | SExpr e ->
        let! _ = typeCheckExpr env funcs e
        Ok ()
    | SBlock stmts ->
        let! _ = typeCheckStmts env funcs stmts
        Ok ()
    | SIf (cond, thenB, elseOpt) ->
        let! tCond = typeCheckExpr env funcs cond
        if tCond <> TBool then Error (TypeError "If condition must be bool")
        else
            let! _ = typeCheckStmt env funcs thenB
            match elseOpt with
            | Some elseB -> typeCheckStmt env funcs elseB
            | None -> Ok ()
    | SWhile (cond, body) ->
        let! tCond = typeCheckExpr env funcs cond
        if tCond <> TBool then Error (TypeError "While condition must be bool")
        else
            typeCheckStmt env funcs body
    | SFunDef (name, params, retType, body) ->
        // add function to funcs
        let paramTypes = params |> List.map snd
        let funcs' = funcs.Add(name, (name :: List.map fst params, paramTypes, retType))
        // type check body in new env with params
        let env' = env |> Map.add name retType
        let env'' = params |> List.fold (fun e (n,t) -> e.Add(n,t)) env'
        let! tBody = typeCheckExpr env'' funcs' body
        if tBody <> retType then Error (TypeError (sprintf "Function %s return type mismatch" name))
        else Ok ()

and typeCheckExpr (env:Map<string,TypeExpr>) (funcs:Map<string,(string list * TypeExpr list * TypeExpr)>) (e:Expr) : Result<TypeExpr, MiniFluxError> =
    match e with
    | EInt _ -> Ok TInt
    | EBool _ -> Ok TBool
    | EStr _ -> Ok TString
    | EVar name ->
        match env.TryFind name with
        | Some t -> Ok t
        | None -> Error (TypeError (sprintf "Undefined variable %s" name))
    | EUniOp (op, e1) ->
        let! t1 = typeCheckExpr env funcs e1
        match op with
        | "-" -> if t1 = TInt then Ok TInt else Error (TypeError "Unary - expects int")
        | "!" -> if t1 = TBool then Ok TBool else Error (TypeError "Unary ! expects bool")
        | _ -> Error (TypeError (sprintf "Unknown unary operator %s" op))
    | EBinOp (op, e1, e2) ->
        let! t1 = typeCheckExpr env funcs e1
        let! t2 = typeCheckExpr env funcs e2
        match op with
        | "+" | "-" -> if t1 = TInt && t2 = TInt then Ok TInt else if op = "+" && t1 = TString && t2 = TString then Ok TString else Error (TypeError (sprintf "Operator %s expects int operands" op))
        | "*" | "/" | "%" -> if t1 = TInt && t2 = TInt then Ok TInt else Error (TypeError (sprintf "Operator %s expects int operands" op))
        | "==" | "!=" -> if t1 = t2 then Ok TBool else Error (TypeError "Equality operators require same type operands")
        | "<" | "<=" | ">" | ">=" -> if t1 = TInt && t2 = TInt then Ok TBool else Error (TypeError "Comparison operators require int operands")
        | "&&" | "||" -> if t1 = TBool && t2 = TBool then Ok TBool else Error (TypeError "Logical operators require bool operands")
        | _ -> Error (TypeError (sprintf "Unknown binary operator %s" op))
    | ECall (EVar name, args) ->
        // function call
        match funcs.TryFind name with
        | Some (_, paramTypes, retType) ->
            if List.length args <> List.length paramTypes then Error (TypeError (sprintf "Function %s expects %d args" name (List.length paramTypes)))
            else
                let! argTypes = args |> List.mapM (typeCheckExpr env funcs) // we need helper
                // check each arg type matches param type
                let rec check i =
                    if i >= List.length paramTypes then Ok retType
                    else if argTypes.[i] = paramTypes.[i] then check (i+1)
                    else Error (TypeError (sprintf "Function %s arg %d type mismatch" name (i+1)))
                check 0
        | None -> Error (TypeError (sprintf "Undefined function %s" name))
    | EFun _ -> Ok TUnit // anonymous functions not used
    | _ -> Error (TypeError "Unsupported expression")

and typeCheckStmts (env:Map<string,TypeExpr>) (funcs:Map<string,(string list * TypeExpr list * TypeExpr)>) (stmts:Stmt list) : Result<unit, MiniFluxError> =
    List.foldM (fun () stmt -> typeCheckStmt env funcs stmt) () stmts

// Helper for List.mapM
and mapM (f:'a -> Result<'b,MiniFluxError>) (xs:'a list) : Result<'b list,MiniFluxError> =
    let rec aux acc xs =
        match xs with
        | [] -> Ok (List.rev acc)
        | h::t ->
            match f h with
            | Ok v -> aux (v::acc) t
            | Error e -> Error e
    aux [] xs

// -------------------- Evaluator ---------------------------------
// runtime environment: map var name -> (mutable bool, Value)
// function environment: map name -> closure

type Closure =
    { Name:string option; Params:string list; Body:Stmt; Env:Map<string,(bool * Value)> }

let rec evalStmt (env:Map<string,(bool * Value)>) (funcs:Map<string,Closure>) (maxSteps:int) (stmt:Stmt) : Result<Value * Map<string,(bool * Value)>, MiniFluxError> =
    if maxSteps <= 0 then Error OutOfGas
    else
        match stmt with
        | SLet (name, e) ->
            let! (v, env') = evalExpr env funcs (maxSteps-1) e
            let env'' = env'.Add(name, (false, v))
            Ok (VUnit, env'')
        | SVar (name, e) ->
            let! (v, env') = evalExpr env funcs (maxSteps-1) e
            let env'' = env'.Add(name, (true, v))
            Ok (VUnit, env'')
        | SAssign (name, e) ->
            match env.TryFind name with
            | Some (mutableFlag, _) when mutableFlag ->
                let! (v, env') = evalExpr env funcs (maxSteps-1) e
                let env'' = env'.Add(name, (true, v))
                Ok (VUnit, env'')
            | Some _ -> Error (RuntimeError (sprintf "Cannot assign to immutable variable %s" name))
            | None -> Error (RuntimeError (sprintf "Undefined variable %s" name))
        | SExpr e ->
            let! (v, env') = evalExpr env funcs (maxSteps-1) e
            Ok (v, env')
        | SBlock stmts ->
            let rec loop env' stmts' =
                match stmts' with
                | [] -> Ok (VUnit, env')
                | [last] -> evalStmt env' funcs maxSteps last
                | h::t ->
                    let! (_, env'') = evalStmt env' funcs maxSteps h
                    loop env'' t
            loop env stmts
        | SIf (cond, thenB, elseOpt) ->
            let! (cval, env') = evalExpr env funcs (maxSteps-1) cond
            match cval with
            | VBool true -> evalStmt env' funcs maxSteps thenB
            | VBool false -> (match elseOpt with
                               | Some elseB -> evalStmt env' funcs maxSteps elseB
                               | None -> Ok (VUnit, env'))
            | _ -> Error (RuntimeError "If condition must evaluate to bool")
        | SWhile (cond, body) ->
            let rec loop env' steps =
                if steps <= 0 then Error OutOfGas
                else
                    let! (cval, env'') = evalExpr env' funcs (steps-1) cond
                    match cval with
                    | VBool true ->
                        let! (_, env''') = evalStmt env'' funcs steps body
                        loop env''' (steps-1)
                    | VBool false -> Ok (VUnit, env'')
                    | _ -> Error (RuntimeError "While condition must evaluate to bool")
            loop env maxSteps
        | SFunDef (name, params, _retType, body) ->
            // create closure with current env
            let closure = { Name=Some name; Params=params |> List.map fst; Body=body; Env=env }
            let funcs' = funcs.Add(name, closure)
            Ok (VUnit, env)

and evalExpr (env:Map<string,(bool * Value)>) (funcs:Map<string,Closure>) (maxSteps:int) (e:Expr) : Result<Value * Map<string,(bool * Value)>, MiniFluxError> =
    if maxSteps <= 0 then Error OutOfGas
    else
        match e with
        | EInt n -> Ok (VInt n, env)
        | EBool b -> Ok (VBool b, env)
        | EStr s -> Ok (VStr s, env)
        | EVar name ->
            match env.TryFind name with
            | Some (_, v) -> Ok (v, env)
            | None -> Error (RuntimeError (sprintf "Undefined variable %s" name))
        | EUniOp (op, e1) ->
            let! (v1, env') = evalExpr env funcs (maxSteps-1) e1
            match op, v1 with
            | "-", VInt n -> Ok (VInt (-n), env')
            | "!", VBool b -> Ok (VBool (not b), env')
            | _, _ -> Error (RuntimeError (sprintf "Unary %s applied to non-appropriate value" op))
        | EBinOp (op, e1, e2) ->
            let! (v1, env') = evalExpr env funcs (maxSteps-1) e1
            let! (v2, env'') = evalExpr env' funcs (maxSteps-1) e2
            match op, v1, v2 with
            | "+", VInt n1, VInt n2 -> Ok (VInt (n1 + n2), env'')
            | "+", VStr s1, VStr s2 -> Ok (VStr (s1 + s2), env'')
            | "-", VInt n1, VInt n2 -> Ok (VInt (n1 - n2), env'')
            | "*", VInt n1, VInt n2 -> Ok (VInt (n1 * n2), env'')
            | "/", VInt n1, VInt 0L -> Error (RuntimeError "division by zero")
            | "/", VInt n1, VInt n2 -> Ok (VInt (n1 / n2), env'')
            | "%", VInt n1, VInt 0L -> Error (RuntimeError "modulo by zero")
            | "%", VInt n1, VInt n2 -> Ok (VInt (n1 % n2), env'')
            | "==", VInt n1, VInt n2 -> Ok (VBool (n1 = n2), env'')
            | "==", VBool b1, VBool b2 -> Ok (VBool (b1 = b2), env'')
            | "==", VStr s1, VStr s2 -> Ok (VBool (s1 = s2), env'')
            | "!=", VInt n1, VInt n2 -> Ok (VBool (n1 <> n2), env'')
            | "!=", VBool b1, VBool b2 -> Ok (VBool (b1 <> b2), env'')
            | "!=", VStr s1, VStr s2 -> Ok (VBool (s1 <> s2), env'')
            | "<", VInt n1, VInt n2 -> Ok (VBool (n1 < n2), env'')
            | "<=", VInt n1, VInt n2 -> Ok (VBool (n1 <= n2), env'')
            | ">", VInt n1, VInt n2 -> Ok (VBool (n1 > n2), env'')
            | ">=", VInt n1, VInt n2 -> Ok (VBool (n1 >= n2), env'')
            | "&&", VBool b1, VBool b2 -> Ok (VBool (b1 && b2), env'')
            | "||", VBool b1, VBool b2 -> Ok (VBool (b1 || b2), env'')
            | _, _, _ -> Error (RuntimeError (sprintf "Binary %s applied to incompatible values" op))
        | ECall (EVar name, args) ->
            // function call
            match funcs.TryFind name with
            | Some closure ->
                // evaluate args
                let rec evalArgs acc ts =
                    match ts with
                    | [] -> Ok (List.rev acc)
                    | h::t ->
                        let! (v, env') = evalExpr env funcs (maxSteps-1) h
                        evalArgs (v::acc) t
                match evalArgs [] args with
                | Ok argVals ->
                    // create new env with params
                    let envWithParams = closure.Env
                    let envWithParams' = List.zip closure.Params argVals |> List.fold (fun e (name, v) -> e.Add(name, (true, v))) envWithParams
                    // evaluate body
                    let! (res, env') = evalStmt envWithParams' funcs (maxSteps-1) closure.Body
                    Ok (res, env)
                | Error e -> Error e
            | None -> Error (RuntimeError (sprintf "Undefined function %s" name))
        | _ -> Error (RuntimeError "Unsupported expression")

// Main eval function
let eval (maxSteps:int) (source:string) : Result<Value, MiniFluxError> =
    match tokenize source with
    | Error e -> Error e
    | Ok tokens ->
        match parseProgram tokens with
        | Error e -> Error e
        | Ok stmts ->
            // type check
            let! _ = typeCheckStmts Map.empty Map.empty stmts
            // evaluate
            let env = Map.empty
            let funcs = Map.empty
            let rec evalStmts env funcs steps stmts =
                match stmts with
                | [] -> Ok (VUnit, env)
                | [last] -> evalStmt env funcs steps last
                | h::t ->
                    let! (_, env') = evalStmt env funcs steps h
                    evalStmts env' funcs steps t
            match evalStmts env funcs maxSteps stmts with
            | Ok (v, _) -> Ok v
            | Error e -> Error e
