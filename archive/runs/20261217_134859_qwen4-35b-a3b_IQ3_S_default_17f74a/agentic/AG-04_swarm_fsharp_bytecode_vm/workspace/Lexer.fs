module MiniFlux.Lexer

open MiniFlux.CoreTypes

(* Simple recursive lexer producing MiniFlux tokens.
   Pure and total: every error path returns Error (LexError ...). *)

let private isDigit (c : char) = c >= '0' && c <= '9'

let private isIdentStart (c : char) =
    (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || c = '_'

let private isIdentPart (c : char) = isIdentStart c || isDigit c

let private isWhitespace (c : char) =
    c = ' ' || c = '\t' || c = '\n' || c = '\r'

(* Skip whitespace and `//` line comments (to end of line). *)
let rec private recSkip (src : string) (i : int) : Result<int, MiniFluxError> =
    if i >= src.Length then
        Ok i
    else
        let c = src.[i]
        if isWhitespace c then
            recSkip src (i + 1)
        elseif c = '/' && i + 1 < src.Length && src.[i + 1] = '/' then
            let mutable j = i + 2
            while j < src.Length && src.[j] <> '\n' do
                j <- j + 1
            recSkip src j
        else
            Ok i

(* Lex a string literal starting at its opening quote. *)
let private lexString (src : string) (start : int) : Result<Token * int, MiniFluxError> =
    let sb = System.Text.StringBuilder()
    let mutable i = start + 1
    let mutable failed = false
    let mutable closed = false
    while not failed && not closed && i < src.Length do
        let c = src.[i]
        if c = '"' then
            closed <- true // closing quote: stop here, i points at it
        elseif c = '\n' then
            failed <- true
        elseif c = '\\' then
            if i + 1 >= src.Length || src.[i + 1] = '\n' then
                failed <- true
            else
                match src.[i + 1] with
                | '"'   -> sb.Append '"'  |> ignore
                | '\\'  -> sb.Append '\\' |> ignore
                | 'n'   -> sb.Append '\n' |> ignore
                | 't'   -> sb.Append '\t' |> ignore
                | other -> sb.Append other |> ignore // unknown escape: emit char as-is
                i <- i + 1
        else
            sb.Append c |> ignore
            i <- i + 1
    if failed || i >= src.Length then
        Error (LexError "unterminated string")
    else
        // src.[i] is the closing quote
        Ok ({ TT = TStrLit (sb.ToString()); Pos = start }, i + 1)

(* Lex a non-negative integer literal starting at `start` (a digit). *)
let private lexNumber (src : string) (start : int) : Result<Token * int, MiniFluxError> =
    let mutable j = start
    while j < src.Length && isDigit src.[j] do
        j <- j + 1
    let text = src.Substring(start, j - start)
    match System.Int64.TryParse(text, System.Globalization.CultureInfo.InvariantCulture) with
    | true, v -> Ok ({ TT = TIntLit v; Pos = start }, j)
    | false, _ -> Error (LexError (sprintf "invalid integer literal '%s'" text))

(* Lex an identifier / keyword starting at `start` (an identifier start char). *)
let private lexIdentifier (src : string) (start : int) : Token * int =
    let mutable j = start
    while j < src.Length && isIdentPart src.[j] do
        j <- j + 1
    let text = src.Substring(start, j - start)
    let tt =
        match text with
        | "let"   -> TLet
        | "var"   -> TVar
        | "if"    -> TIf
        | "else"  -> TElse
        | "while" -> TWhile
        | "fn"    -> TFn
        | "true"  -> TBoolLit true
        | "false" -> TBoolLit false
        | _       -> TIdent text
    ({ TT = tt; Pos = start }, j)

(* Lex a single token starting at index `i` (not whitespace/comment). *)
let private lexToken (src : string) (i : int) : Result<Token * int, MiniFluxError> =
    let c = src.[i]
    let peekIs (expected : char) = i + 1 < src.Length && src.[i + 1] = expected
    let single tt = Ok ({ TT = tt; Pos = i }, i + 1)
    let pair tt = Ok ({ TT = tt; Pos = i }, i + 2)
    let unexpected () = Error (LexError (sprintf "unexpected character '%c'" c))
    if c = '"' then
        lexString src i
    elif isDigit c then
        lexNumber src i
    elif isIdentStart c then
        Ok (lexIdentifier src i)
    else
        match c with
        | '(' -> single TLParen
        | ')' -> single TRParen
        | '{' -> single TLBrace
        | '}' -> single TRBrace
        | ';' -> single TSemi
        | ',' -> single TComma
        | ':' -> single TColon
        | '+' -> single TPlus
        | '*' -> single TStar
        | '/' -> single TSlash
        | '%' -> single TPercent
        | '!' -> if peekIs '=' then pair TNotEq else single TNot
        | '=' -> if peekIs '=' then pair TEq else single TAssign
        | '<' -> if peekIs '=' then pair TLessEq else single TLess
        | '>' -> if peekIs '=' then pair TGreaterEq else single TGreater
        | '&' -> if peekIs '&' then pair TAndAnd else unexpected ()
        | '|' -> if peekIs '|' then pair TOrOr else unexpected ()
        | '-' -> if peekIs '>' then pair TArrow else single TMinus
        | _ -> unexpected ()

(* Main tail-recursive tokenization loop. *)
let tokenize (source : string) : Result<Token list, MiniFluxError> =
    let rec loop (src : string) (i : int) (acc : Token list) =
        match recSkip src i with
        | Error e -> Error e
        | Ok j ->
            if j >= src.Length then
                Ok (List.rev ({ TT = TEOI; Pos = src.Length } :: acc))
            else
                match lexToken src j with
                | Error e -> Error e
                | Ok (tok, k) -> loop src k (tok :: acc)
    try
        loop source 0 []
    with :? System.Exception as ex ->
        Error (LexError ex.Message)