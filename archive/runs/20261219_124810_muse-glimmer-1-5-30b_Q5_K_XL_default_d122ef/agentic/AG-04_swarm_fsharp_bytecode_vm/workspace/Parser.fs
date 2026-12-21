module MiniFlux.Parser

open MiniFlux.CoreTypes

let parse (tokens: Token list) : Result<Stmt list, MiniFluxError> =
    try
        let toks = Array.ofList tokens
        let mutable pos = 0

        let peek () : Token =
            if pos < toks.Length then toks.[pos] else TEOF

        let peekAt (offset: int) : Token =
            let idx = pos + offset
            if idx < toks.Length then toks.[idx] else TEOF

        let advance () : Token =
            if pos < toks.Length then
                let t = toks.[pos]
                pos <- pos + 1
                t
            else
                TEOF

        let advanceUnit () : unit =
            advance() |> ignore

        let peekIs (t: Token) : bool = peek() = t

        let consumeIf (t: Token) : bool =
            if peekIs t then
                advanceUnit()
                true
            else
                false

        let expect (t: Token) (message: string) : Result<unit, MiniFluxError> =
            if peekIs t then
                advanceUnit()
                Ok ()
            else
                Error (ParseError (sprintf "%s, found %A" message (peek())))

        let expectIdent () : Result<string, MiniFluxError> =
            match peek() with
            | TIdent name ->
                advanceUnit()
                Ok name
            | tok ->
                Error (ParseError (sprintf "expected identifier, found %A" tok))

        let rec parseType () : Result<TypeExpr, MiniFluxError> =
            match peek() with
            | TIdent name when name = "int" ->
                advanceUnit()
                Ok TInt
            | TIdent name when name = "bool" ->
                advanceUnit()
                Ok TBool
            | TIdent name when name = "str" ->
                advanceUnit()
                Ok TStr
            | TIdent name when name = "unit" ->
                advanceUnit()
                Ok TUnit
            | TIdent name ->
                Error (ParseError (sprintf "unknown type '%s'" name))
            | TFn ->
                advanceUnit()
                expect TLParen "expected '(' after 'fn' in type"
                |> Result.bind (fun () ->
                    let rec typeListLoop (accRev: TypeExpr list) : Result<TypeExpr list, MiniFluxError> =
                        match parseType() with
                        | Error e -> Error e
                        | Ok t ->
                            let acc = t :: accRev
                            if consumeIf TComma then
                                typeListLoop acc
                            else
                                Ok (List.rev acc)

                    let paramTypesResult =
                        if peekIs TRParen then
                            Ok []
                        else
                            typeListLoop []

                    paramTypesResult
                    |> Result.bind (fun paramTypes ->
                        expect TRParen "expected ')' in function type"
                        |> Result.bind (fun () ->
                            expect TArrow "expected '->' in function type"
                            |> Result.bind (fun () ->
                                parseType()
                                |> Result.map (fun returnType -> TFun (paramTypes, returnType)))))
            | tok ->
                Error (ParseError (sprintf "expected type, found %A" tok))

        and parseParams () : Result<Param list, MiniFluxError> =
            expect TLParen "expected '(' in parameter list"
            |> Result.bind (fun () ->
                let rec paramLoop (accRev: Param list) : Result<Param list, MiniFluxError> =
                    match expectIdent() with
                    | Error e -> Error e
                    | Ok name ->
                        let typeResult =
                            if peekIs TColon then
                                advanceUnit()
                                parseType() |> Result.map Some
                            else
                                Ok None

                        match typeResult with
                        | Error e -> Error e
                        | Ok typeOpt ->
                            let acc = { Name = name; Type = typeOpt } :: accRev
                            if consumeIf TComma then
                                paramLoop acc
                            else
                                Ok (List.rev acc)

                let paramsResult =
                    if peekIs TRParen then
                        Ok []
                    else
                        paramLoop []

                paramsResult
                |> Result.bind (fun params ->
                    expect TRParen "expected ')' in parameter list"
                    |> Result.map (fun () -> params)))

        and parseOptionalReturnType () : Result<TypeExpr option, MiniFluxError> =
            if peekIs TArrow then
                advanceUnit()
                parseType() |> Result.map Some
            else
                Ok None

        and parseFnRest () : Result<Param list * TypeExpr option * Stmt list, MiniFluxError> =
            parseParams()
            |> Result.bind (fun params ->
                parseOptionalReturnType()
                |> Result.bind (fun returnType ->
                    parseBraceBlock()
                    |> Result.map (fun body -> (params, returnType, body))))

        and parseBraceBlock () : Result<Stmt list, MiniFluxError> =
            expect TLBrace "expected '{'"
            |> Result.bind (fun () ->
                parseStmtSequence()
                |> Result.bind (fun stmts ->
                    expect TRBrace "expected '}'"
                    |> Result.map (fun () -> stmts)))

        and parseStmtSequence () : Result<Stmt list, MiniFluxError> =
            let rec loop (accRev: Stmt list) : Result<Stmt list, MiniFluxError> =
                match peek() with
                | TEOF | TRBrace -> Ok (List.rev accRev)
                | _ ->
                    match parseStmt() with
                    | Error e -> Error e
                    | Ok stmt -> loop (stmt :: accRev)

            loop []

        and parseStmt () : Result<Stmt, MiniFluxError> =
            match peek() with
            | TLet ->
                advanceUnit()
                expectIdent()
                |> Result.bind (fun name ->
                    expect TAssign "expected '=' in let binding"
                    |> Result.bind (fun () ->
                        parseExpr()
                        |> Result.bind (fun expr ->
                            let _ = consumeIf TSemicolon
                            Ok (SLet (name, expr)))))
            | TVar ->
                advanceUnit()
                expectIdent()
                |> Result.bind (fun name ->
                    expect TAssign "expected '=' in var binding"
                    |> Result.bind (fun () ->
                        parseExpr()
                        |> Result.bind (fun expr ->
                            let _ = consumeIf TSemicolon
                            Ok (SVar (name, expr)))))
            | TFn when (match peekAt 1 with | TIdent _ -> true | _ -> false) ->
                advanceUnit()
                expectIdent()
                |> Result.bind (fun name ->
                    parseFnRest()
                    |> Result.bind (fun (params, returnType, body) ->
                        let _ = consumeIf TSemicolon
                        Ok (SFnDecl (name, params, returnType, body))))
            | TIdent name when peekAt 1 = TAssign ->
                advanceUnit()
                advanceUnit()
                parseExpr()
                |> Result.bind (fun expr ->
                    let _ = consumeIf TSemicolon
                    Ok (SAssign (name, expr)))
            | _ ->
                parseExpr()
                |> Result.bind (fun expr ->
                    if consumeIf TSemicolon then
                        Ok (SExpr (expr, true))
                    else
                        Ok (SExpr (expr, false)))

        and parseExpr () : Result<Expr, MiniFluxError> = parseOr()

        and parseOr () : Result<Expr, MiniFluxError> =
            match parseAnd() with
            | Error e -> Error e
            | Ok left ->
                let rec loop (acc: Expr) : Result<Expr, MiniFluxError> =
                    if peekIs TOrOr then
                        advanceUnit()
                        match parseAnd() with
                        | Error e -> Error e
                        | Ok right -> loop (EBinOp (Or, acc, right))
                    else
                        Ok acc

                loop left

        and parseAnd () : Result<Expr, MiniFluxError> =
            match parseComparison() with
            | Error e -> Error e
            | Ok left ->
                let rec loop (acc: Expr) : Result<Expr, MiniFluxError> =
                    if peekIs TAndAnd then
                        advanceUnit()
                        match parseComparison() with
                        | Error e -> Error e
                        | Ok right -> loop (EBinOp (And, acc, right))
                    else
                        Ok acc

                loop left

        and parseComparison () : Result<Expr, MiniFluxError> =
            match parseAdd() with
            | Error e -> Error e
            | Ok left ->
                let rec loop (acc: Expr) : Result<Expr, MiniFluxError> =
                    let opOpt =
                        match peek() with
                        | TEqEq -> Some Eq
                        | TNotEq -> Some Ne
                        | TLt -> Some Lt
                        | TLtEq -> Some Le
                        | TGt -> Some Gt
                        | TGtEq -> Some Ge
                        | _ -> None

                    match opOpt with
                    | None -> Ok acc
                    | Some op ->
                        advanceUnit()
                        match parseAdd() with
                        | Error e -> Error e
                        | Ok right -> loop (EBinOp (op, acc, right))

                loop left

        and parseAdd () : Result<Expr, MiniFluxError> =
            match parseMul() with
            | Error e -> Error e
            | Ok left ->
                let rec loop (acc: Expr) : Result<Expr, MiniFluxError> =
                    let opOpt =
                        match peek() with
                        | TPlus -> Some Add
                        | TMinus -> Some Sub
                        | _ -> None

                    match opOpt with
                    | None -> Ok acc
                    | Some op ->
                        advanceUnit()
                        match parseMul() with
                        | Error e -> Error e
                        | Ok right -> loop (EBinOp (op, acc, right))

                loop left

        and parseMul () : Result<Expr, MiniFluxError> =
            match parseUnary() with
            | Error e -> Error e
            | Ok left ->
                let rec loop (acc: Expr) : Result<Expr, MiniFluxError> =
                    let opOpt =
                        match peek() with
                        | TStar -> Some Mul
                        | TSlash -> Some Div
                        | TPercent -> Some Mod
                        | _ -> None

                    match opOpt with
                    | None -> Ok acc
                    | Some op ->
                        advanceUnit()
                        match parseUnary() with
                        | Error e -> Error e
                        | Ok right -> loop (EBinOp (op, acc, right))

                loop left

        and parseUnary () : Result<Expr, MiniFluxError> =
            if peekIs TMinus then
                advanceUnit()
                parseUnary() |> Result.map (fun e -> EUnary (Neg, e))
            elif peekIs TBang then
                advanceUnit()
                parseUnary() |> Result.map (fun e -> EUnary (Not, e))
            else
                parsePostfix()

        and parsePostfix () : Result<Expr, MiniFluxError> =
            match parsePrimary() with
            | Error e -> Error e
            | Ok expr ->
                let rec loop (acc: Expr) : Result<Expr, MiniFluxError> =
                    if peekIs TLParen then
                        advanceUnit()

                        let argsResult =
                            if peekIs TRParen then
                                Ok []
                            else
                                let rec argLoop (accRev: Expr list) : Result<Expr list, MiniFluxError> =
                                    match parseExpr() with
                                    | Error e -> Error e
                                    | Ok arg ->
                                        let acc2 = arg :: accRev
                                        if consumeIf TComma then
                                            argLoop acc2
                                        else
                                            Ok (List.rev acc2)

                                argLoop []

                        match argsResult with
                        | Error e -> Error e
                        | Ok args ->
                            match expect TRParen "expected ')' after arguments" with
                            | Error e -> Error e
                            | Ok () -> loop (ECall (acc, args))
                    else
                        Ok acc

                loop expr

        and parseIf () : Result<Expr, MiniFluxError> =
            advanceUnit()
            parseExpr()
            |> Result.bind (fun cond ->
                parseBraceBlock()
                |> Result.bind (fun thenBlock ->
                    if peekIs TElse then
                        advanceUnit()
                        if peekIs TIf then
                            parseIf()
                            |> Result.map (fun inner ->
                                EIf (cond, thenBlock, Some [ SExpr (inner, false) ]))
                        else
                            parseBraceBlock()
                            |> Result.map (fun elseBlock -> EIf (cond, thenBlock, Some elseBlock))
                    else
                        Ok (EIf (cond, thenBlock, None))))

        and parsePrimary () : Result<Expr, MiniFluxError> =
            match peek() with
            | TIntLit value ->
                advanceUnit()
                Ok (EInt value)
            | TStrLit text ->
                advanceUnit()
                Ok (EStr text)
            | TTrue ->
                advanceUnit()
                Ok (EBool true)
            | TFalse ->
                advanceUnit()
                Ok (EBool false)
            | TIdent name ->
                advanceUnit()
                Ok (EVar name)
            | TLParen ->
                advanceUnit()
                parseExpr()
                |> Result.bind (fun expr ->
                    expect TRParen "expected ')'"
                    |> Result.map (fun () -> expr))
            | TLBrace ->
                advanceUnit()
                parseStmtSequence()
                |> Result.bind (fun stmts ->
                    expect TRBrace "expected '}'"
                    |> Result.map (fun () -> EBlock stmts))
            | TIf -> parseIf()
            | TWhile ->
                advanceUnit()
                parseExpr()
                |> Result.bind (fun cond ->
                    parseBraceBlock()
                    |> Result.map (fun body -> EWhile (cond, body)))
            | TFn ->
                advanceUnit()
                let nameOpt =
                    match peek() with
                    | TIdent name ->
                        advanceUnit()
                        Some name
                    | _ -> None

                parseFnRest()
                |> Result.map (fun (params, returnType, body) -> EFn (nameOpt, params, returnType, body))
            | tok ->
                Error (ParseError (sprintf "unexpected token %A" tok))

        match parseStmtSequence() with
        | Error e -> Error e
        | Ok stmts ->
            if peekIs TEOF then
                Ok stmts
            else
                Error (ParseError (sprintf "unexpected token %A, expected end of input" (peek())))
    with
    | ex ->
        Error (ParseError (sprintf "parse error: %s" ex.Message))

let parseProgram = parse
