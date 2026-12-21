module MiniFlux.Lexer

open MiniFlux.CoreTypes
open System
open System.Globalization
open System.Text

let private isDigit (c: char) : bool =
    c >= '0' && c <= '9'

let private isIdentStart (c: char) : bool =
    (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || c = '_'

let private isIdentChar (c: char) : bool =
    isIdentStart c || isDigit c

let private isWhitespace (c: char) : bool =
    c = ' ' || c = '\t' || c = '\n' || c = '\r'

let private keywordOrIdent (word: string) : Token =
    match word with
    | "let" -> TLet
    | "var" -> TVar
    | "fn" -> TFn
    | "if" -> TIf
    | "else" -> TElse
    | "while" -> TWhile
    | "true" -> TTrue
    | "false" -> TFalse
    | _ -> TIdent word

let tokenize (source: string) : Result<Token list, MiniFluxError> =
    let length = source.Length

    let rec loop (pos: int) (acc: Token list) : Result<Token list, MiniFluxError> =
        if pos >= length then
            Ok(List.rev (TEOF :: acc))
        else
            let c = source.[pos]
            let hasNext = pos + 1 < length
            let next = if hasNext then source.[pos + 1] else '\000'

            if isWhitespace c then
                loop (pos + 1) acc
            elif c = '/' && hasNext && next = '/' then
                // Single-line comment: skip to (but not past) the newline / CR,
                // or to EOF. The newline itself is handled as whitespace.
                let rec skipComment i =
                    if i >= length || source.[i] = '\n' || source.[i] = '\r' then
                        i
                    else
                        skipComment (i + 1)

                loop (skipComment (pos + 2)) acc
            elif isDigit c then
                let rec scanDigits i =
                    if i < length && isDigit source.[i] then
                        scanDigits (i + 1)
                    else
                        i

                let endPos = scanDigits (pos + 1)
                let text = source.Substring(pos, endPos - pos)
                let mutable value = 0L

                if Int64.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, &value) then
                    loop endPos (TIntLit value :: acc)
                else
                    Error(LexError(sprintf "Integer literal out of range: %s" text))
            elif isIdentStart c then
                let rec scanIdent i =
                    if i < length && isIdentChar source.[i] then
                        scanIdent (i + 1)
                    else
                        i

                let endPos = scanIdent (pos + 1)
                let word = source.Substring(pos, endPos - pos)
                loop endPos (keywordOrIdent word :: acc)
            elif c = '"' then
                let builder = StringBuilder()

                let rec scanString i : Result<int, MiniFluxError> =
                    if i >= length then
                        Error(LexError "Unterminated string literal")
                    else
                        let ch = source.[i]

                        if ch = '"' then
                            Ok(i + 1)
                        elif ch = '\\' then
                            if i + 1 >= length then
                                Error(LexError "Unterminated string literal")
                            else
                                match source.[i + 1] with
                                | '"' ->
                                    builder.Append('"') |> ignore
                                    scanString (i + 2)
                                | '\\' ->
                                    builder.Append('\\') |> ignore
                                    scanString (i + 2)
                                | 'n' ->
                                    builder.Append('\n') |> ignore
                                    scanString (i + 2)
                                | 't' ->
                                    builder.Append('\t') |> ignore
                                    scanString (i + 2)
                                | 'r' ->
                                    builder.Append('\r') |> ignore
                                    scanString (i + 2)
                                | other ->
                                    Error(LexError(sprintf "Unknown escape sequence: \\%c" other))
                        else
                            builder.Append(ch) |> ignore
                            scanString (i + 1)

                match scanString (pos + 1) with
                | Ok endPos -> loop endPos (TStrLit(builder.ToString()) :: acc)
                | Error e -> Error e
            // Two-character operators, longest match first.
            elif c = '|' && hasNext && next = '|' then
                loop (pos + 2) (TOrOr :: acc)
            elif c = '&' && hasNext && next = '&' then
                loop (pos + 2) (TAndAnd :: acc)
            elif c = '=' && hasNext && next = '=' then
                loop (pos + 2) (TEqEq :: acc)
            elif c = '!' && hasNext && next = '=' then
                loop (pos + 2) (TNotEq :: acc)
            elif c = '<' && hasNext && next = '=' then
                loop (pos + 2) (TLtEq :: acc)
            elif c = '>' && hasNext && next = '=' then
                loop (pos + 2) (TGtEq :: acc)
            elif c = '-' && hasNext && next = '>' then
                loop (pos + 2) (TArrow :: acc)
            // Single-character operators / punctuation.
            elif c = '+' then
                loop (pos + 1) (TPlus :: acc)
            elif c = '-' then
                loop (pos + 1) (TMinus :: acc)
            elif c = '*' then
                loop (pos + 1) (TStar :: acc)
            elif c = '/' then
                loop (pos + 1) (TSlash :: acc)
            elif c = '%' then
                loop (pos + 1) (TPercent :: acc)
            elif c = '!' then
                loop (pos + 1) (TBang :: acc)
            elif c = '<' then
                loop (pos + 1) (TLt :: acc)
            elif c = '>' then
                loop (pos + 1) (TGt :: acc)
            elif c = '=' then
                loop (pos + 1) (TAssign :: acc)
            elif c = '(' then
                loop (pos + 1) (TLParen :: acc)
            elif c = ')' then
                loop (pos + 1) (TRParen :: acc)
            elif c = '{' then
                loop (pos + 1) (TLBrace :: acc)
            elif c = '}' then
                loop (pos + 1) (TRBrace :: acc)
            elif c = ',' then
                loop (pos + 1) (TComma :: acc)
            elif c = ';' then
                loop (pos + 1) (TSemicolon :: acc)
            elif c = ':' then
                loop (pos + 1) (TColon :: acc)
            elif c = '&' || c = '|' then
                Error(LexError(sprintf "Unexpected character: %c (did you mean '&&' or '||'?)" c))
            else
                Error(LexError(sprintf "Unexpected character: %c" c))

    loop 0 []

let lex = tokenize
