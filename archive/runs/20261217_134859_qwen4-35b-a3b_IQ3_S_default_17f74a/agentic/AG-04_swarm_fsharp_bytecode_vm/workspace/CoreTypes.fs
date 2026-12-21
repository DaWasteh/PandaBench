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

(* ============================================================
   SHARED CONTRACT (all 4 subsystems compile against these)
   ============================================================ *)

(* ---------- Tokens (Lexer -> Parser) ---------- *)
type TokenType =
    | TIntLit of int64      // integer literal
    | TBoolLit of bool      // true / false
    | TStrLit of string     // string literal (escapes already resolved)
    | TIdent of string      // identifier
    | TLet                 // let
    | TVar                 // var
    | TIf                  // if
    | TElse                // else
    | TWhile               // while
    | TFn                  // fn
    | TLParen              // (
    | TRParen              // )
    | TLBrace              // {
    | TRBrace              // }
    | TSemi                // ;
    | TComma               // ,
    | TColon               // :
    | TArrow               // ->
    | TAssign              // =
    | TPlus                // +
    | TMinus               // -
    | TStar                // *
    | TSlash               // /
    | TPercent             // %
    | TEq                  // ==
    | TNotEq               // !=
    | TLess                // <
    | TLessEq              // <=
    | TGreater             // >
    | TGreaterEq           // >=
    | TAndAnd              // &&
    | TOrOr                // ||
    | TNot                 // !
    | TEOI                 // end of input

type Token = { TT : TokenType; Pos : int }

(* ---------- Type expressions (annotations) ---------- *)
type TypeExpr =
    | TBase of string              // "int" | "bool" | "str" | "unit"
    | TFun of TypeExpr list * TypeExpr  // parameter types -> return type

(* ---------- Abstract syntax (Parser -> Checker & VM) ---------- *)
(* Blocks are statement lists. Block value = value of final SExpr, or VUnit
   if the block is empty or ends with `;` / a non-expression statement. *)
and Block = Stmt list

and Stmt =
    | SLet of name:string * value:Expr          // let x = expr;   (immutable)
    | SVar of name:string * value:Expr          // var x = expr;   (mutable)
    | SAssign of name:string * value:Expr       // x = expr;       (reassignment)
    | SExpr of expr:Expr                        // expression used as statement (incl. EIf/EWhile/EFun)

and Expr =
    | EInt of int64
    | EBool of bool
    | EStr of string
    | EVar of string
    | EBin of op:string * left:Expr * right:Expr
        // op in "||" "&&" "==" "!=" "<" "<=" ">" ">=" "+" "-" "*" "/" "%"
    | EUn of op:string * operand:Expr           // op in "!" "-"
    | ECall of callee:Expr * args:Expr list     // supports chained: makeAdder(10)(5)
    | EFun of name:string option                // Some n = named decl / None = anonymous
             * params:(string * TypeExpr) list
             * returnType:TypeExpr option
             * body:Block
    | EIf of cond:Expr * thenBlock:Block * elseBlock:Block option
    | EWhile of cond:Expr * body:Block
    | EBlock of Block

(* ---------- Shared IR (optional bytecode layer; VM may tree-walk Expr/Stmt) ---------- *)
type Instr =
    | IPushInt of int64
    | IPushBool of bool
    | IPushStr of string
    | ILoad of string
    | IStore of string
    | IPop of int
    | ICall of argc:int
    | IRet
    | IBranch of target:int
    | IJump of target:int
    | IBinOp of string
    | IUnOp of string
    | INop

type Chunk = { Code : Instr list }