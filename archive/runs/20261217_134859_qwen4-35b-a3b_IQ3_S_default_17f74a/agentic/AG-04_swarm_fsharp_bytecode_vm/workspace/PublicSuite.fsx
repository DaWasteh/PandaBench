#load "CoreTypes.fs"
#load "Lexer.fs"
#load "Parser.fs"
#load "Checker.fs"
#load "Vm.fs"
#load "Pipeline.fs"

open MiniFlux.CoreTypes
open MiniFlux.Pipeline

let assertEq label expected actual =
    if expected <> actual then
        failwithf "FAIL [%s]: expected %A, got %A" label expected actual

// 1. Arithmetic precedence + comments
assertEq "arith" (Ok (VInt 14L)) (eval 1000 "// comment\n2 + 3 * 4")

// 2. Recursion
assertEq "fact" (Ok (VInt 120L)) (eval 5000 "fn fact(n: int) -> int { if n <= 1 { 1 } else { n * fact(n - 1) } } fact(5)")

// 3. Static type error in dead branch caught before runtime
match eval 1000 "if false { 1 + true } else { 42 }" with
| Error (TypeError _) -> ()
| other -> failwithf "FAIL [dead_branch_type]: expected TypeError, got %A" other

// 4. OutOfGas on infinite loop
assertEq "gas" (Error OutOfGas) (eval 50 "var i = 0; while true { i = i + 1; } i")

printfn "PUBLIC_SUITE_OK=4/4"
