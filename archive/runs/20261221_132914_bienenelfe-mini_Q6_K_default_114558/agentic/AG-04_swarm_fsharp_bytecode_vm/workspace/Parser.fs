module MiniFlux.Parser

open MiniFlux.Lexer
open MiniFlux.CoreTypes

let parse (tokens: Token[]) : Expr =
    ExprInt 0

let parseStmt (tokens: Token[]) : Stmt =
    Block (ExprInt 0)
