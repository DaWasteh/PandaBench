module MiniFlux.CoreTypes

[<StructuralEquality; StructuralComparison>]

type Value =
    | VInt of int64
    | VBool of bool
    | VStr of string
    | VUnit

// Runtime representation of functions is not part of Value

type MiniFluxError =
    | LexError of string
    | ParseError of string
    | TypeError of string
    | RuntimeError of string
    | OutOfGas

// --- Tokens for lexer -----------------------------------------------
[<StructuralEquality; StructuralComparison>]

type Token =
    | TInt of int64
    | TBool of bool
    | TString of string
    | TIdent of string
    | TKeyword of string
    | TOperator of string
    | TSymbol of char
    | TEOF

// --- Type system -----------------------------------------------
[<StructuralEquality; StructuralComparison>]

type TypeExpr =
    | TInt
    | TBool
    | TString
    | TUnit
    | TFun of TypeExpr list * TypeExpr

// --- AST ------------------------------------------------------------
[<StructuralEquality; StructuralComparison>]

type Expr =
    | EInt of int64
    | EBool of bool
    | EStr of string
    | EVar of string
    | EBinOp of string * Expr * Expr
    | EUniOp of string * Expr
    | ECall of Expr * Expr list
    | EFun of string list * Expr   // anonymous function

[<StructuralEquality; StructuralComparison>]

type Stmt =
    | SLet of string * Expr
    | SVar of string * Expr
    | SAssign of string * Expr
    | SExpr of Expr
    | SBlock of Stmt list
    | SIf of Expr * Stmt * Stmt option
    | SWhile of Expr * Stmt
    | SFunDef of string * (string * TypeExpr) list * TypeExpr * Stmt

// --- Runtime IR (simplified) ---------------------------------------
[<StructuralEquality; StructuralComparison>]

type Instr =
    | PushInt of int64
    | PushBool of bool
    | PushStr of string
    | LoadVar of string
    | StoreVar of string
    | Add
    | Sub
    | Mul
    | Div
    | Mod
    | Neg
    | Not
    | Eq
    | Neq
    | Lt
    | Le
    | Gt
    | Ge
    | And
    | Or
    | If of int
    | While of int
    | Call of string
    | Return

// The VM will use a map of function names to closures (not part of IR)
