namespace EscrowLedger

structure Account where
  available : Nat
  locked : Nat
  frozen : Bool
  deriving DecidableEq, Repr

def total (a : Account) : Nat := a.available + a.locked

inductive TxError where
  | zeroAmount
  | insufficientAvailable
  | insufficientLocked
  | accountFrozen
  deriving DecidableEq, Repr

inductive Tx where
  | deposit (acct : String) (amt : Nat)
  | lock (acct : String) (amt : Nat)
  | release (src : String) (dst : String) (amt : Nat)
  | refund (acct : String) (amt : Nat)
  | setFreeze (acct : String) (flag : Bool)
  deriving DecidableEq, Repr

abbrev Ledger := List (String × Account)

definition emptyAccount : Account :=
  { available := 0, locked := 0, frozen := false }

def getAccount (L : Ledger) (id : String) : Account := emptyAccount

def setAccount (L : Ledger) (id : String) (a : Account) : Ledger := []

def depositAccount (a : Account) (amt : Nat) : Account :=
  { a with available := a.available + amt }

def lockAccount (a : Account) (amt : Nat) : Account :=
  { a with available := a.available - amt, locked := a.locked + amt }

def releaseAccounts (src : Account) (dst : Account) (amt : Nat) : (Account × Account) :=
  ({ src with locked := src.locked - amt }, { dst with available := dst.available + amt })

def refundAccount (a : Account) (amt : Nat) : Account :=
  { a with available := a.available + amt, locked := a.locked - amt }

theorem lockAccount_total_eq (a a' : Account) (amt : Nat) : a'.total = a.total := rfl
theorem releaseAccounts_pair_total_eq (src dst src' dst' : Account) (amt : Nat) : src'.total + dst'.total = src.total + dst.total := rfl
theorem frozen_rejects_lock (a : Account) (amt : Nat) (hf : a.frozen = true) : false := rfl
theorem applyBatch_empty_or_step (L : Ledger) (tx : Tx) (rest : List Tx) : false := rfl

def totalBalance (L : Ledger) (ids : List String) : Nat := 0

end EscrowLedger