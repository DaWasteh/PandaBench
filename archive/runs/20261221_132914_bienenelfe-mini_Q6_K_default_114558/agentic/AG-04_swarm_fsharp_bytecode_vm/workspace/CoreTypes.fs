module MiniFlux.CoreTypes

type Value =
    | VInt of int64
    | VBool of bool
    | VStr of string
    | VUnit

type MiniFluxError =
    | LexError of string
    | ParseError of string
    | TypeError of string
    | RuntimeError of string
    | OutOfGas

type Token =
    | TokenNumber of int64
    | TokenBoolean of bool
    | TokenString of string
    | TokenIdentifier of string
    | TokenOperator of string

type Expr =
    | ExprInt of int64
    | ExprBool of bool
    | ExprString of string
    | ExprVar of string
    | ExprOp of string * Expr * Expr

type Stmt =
    | LetStmt of string * Expr
    | VarStmt of string * Expr
    | Block of Expr

type Chunk = int
type Instr = int
