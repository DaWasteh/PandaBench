module MiniFlux.CoreTypes

[<StructuralEquality; StructuralComparison>]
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

// ---------- Tokens (Lexer -> Parser) ----------
type Token =
    | TIntLit of int64
    | TStrLit of string
    | TIdent of string
    | TTrue
    | TFalse
    | TLet
    | TVar
    | TFn
    | TIf
    | TElse
    | TWhile
    | TLParen
    | TRParen
    | TLBrace
    | TRBrace
    | TComma
    | TSemicolon
    | TColon
    | TArrow // ->
    | TAssign // =
    | TEqEq // ==
    | TNotEq // !=
    | TLt // <
    | TLtEq // <=
    | TGt // >
    | TGtEq // >=
    | TPlus // +
    | TMinus // -
    | TStar // *
    | TSlash // /
    | TPercent // %
    | TBang // !
    | TAndAnd // &&
    | TOrOr // ||
    | TEOF

// ---------- Types ----------
type TypeExpr =
    | TInt
    | TBool
    | TStr
    | TUnit
    | TFun of TypeExpr list * TypeExpr
    | TUnknown // placeholder for unannotated parameters / inferred positions; compatible with anything

type Param = { Name: string; Type: TypeExpr option }

// ---------- Operators ----------
type BinOp =
    | Add | Sub | Mul | Div | Mod
    | Eq | Ne | Lt | Le | Gt | Ge
    | And | Or

type UnOp =
    | Neg // unary -
    | Not // !

// ---------- AST ----------
// Expr and Stmt are the shared IR used by Checker and Vm (tree-walking VM).
type Expr =
    | EInt of int64
    | EBool of bool
    | EStr of string
    | EUnit
    | EVar of string
    | EBinOp of BinOp * Expr * Expr
    | EUnary of UnOp * Expr
    | ECall of Expr * Expr list
    | EIf of Expr * Stmt list * Stmt list option // cond, thenBlock, elseBlock option
    | EWhile of Expr * Stmt list
    | EBlock of Stmt list
    | EFn of string option * Param list * TypeExpr option * Stmt list // name option (None = anonymous), params, return annotation, body

and Stmt =
    | SLet of string * Expr
    | SVar of string * Expr
    | SAssign of string * Expr
    | SFnDecl of string * Param list * TypeExpr option * Stmt list
    // SExpr (expr, terminatedBySemicolon)
    //   terminatedBySemicolon = true  -> expression statement; its value is discarded,
    //                                    and if it is the last item of a block, the block yields VUnit.
    //   terminatedBySemicolon = false -> unterminated expression; if it is the last item
    //                                    of a block / program, the block yields its value.
    | SExpr of Expr * bool

// ---------- Runtime values for the VM ----------
// Public `Value` has no function case, so the VM uses RuntimeValue internally.
// MiniFlux.Vm.run converts the final RuntimeValue to Value (a final closure
// becomes Error (RuntimeError ...)).
type Cell = { mutable Value: RuntimeValue; Mutable: bool }
and Env = Map<string, Cell>
and Closure =
    { Params: Param list
      ReturnType: TypeExpr option
      Body: Stmt list
      mutable CapturedEnv: Env }
and RuntimeValue =
    | RInt of int64
    | RBool of bool
    | RStr of string
    | RUnit
    | RClosure of Closure
