/-
  Escrow & Capability Ledger — formally verified core (Lean 4).
  Zero `sorry`, zero `admit`, zero `axiom`, zero `unsafe`, zero `partial`.
-/

namespace EscrowLedger

/-- A ledger account: available funds, locked (escrowed) funds, and a freeze flag. -/
structure Account where
  available : Nat
  locked : Nat
  frozen : Bool
  deriving DecidableEq, Repr

/-- Total funds controlled by an account. -/
def Account.total (a : Account) : Nat :=
  a.available + a.locked

/-- Errors that may be raised by a transaction. -/
inductive TxError where
  | zeroAmount
  | insufficientAvailable
  | insufficientLocked
  | accountFrozen
  deriving DecidableEq, Repr

/-- Ledger transactions. -/
inductive Tx where
  | deposit (acct : String) (amt : Nat)
  | lock (acct : String) (amt : Nat)
  | release (src : String) (dst : String) (amt : Nat)
  | refund (acct : String) (amt : Nat)
  | setFreeze (acct : String) (flag : Bool)
  deriving DecidableEq, Repr

/-- A ledger is a list of (account id, account) pairs. -/
abbrev Ledger := List (String × Account)

/-- The account used for unknown ids. -/
def emptyAccount : Account := { available := 0, locked := 0, frozen := false }

/-- Look up an account; unknown ids map to `emptyAccount`. -/
def getAccount (L : Ledger) (id : String) : Account :=
  match L.find? (fun p => p.1 == id) with
  | some (_, a) => a
  | none => emptyAccount

/-- Replace the entry for `id` if present, otherwise append `(id, a)` (no duplicate keys). -/
def setAccount (L : Ledger) (id : String) (a : Account) : Ledger :=
  if L.any (fun p => p.1 == id) then
    L.map fun p => if p.1 == id then (id, a) else p
  else
    L ++ [(id, a)]

/-- Deposit: positive amounts always succeed (even on frozen accounts). -/
def depositAccount (a : Account) (amt : Nat) : Except TxError Account :=
  if amt == 0 then
    Except.error TxError.zeroAmount
  else
    Except.ok { a with available := a.available + amt }

/-- Lock: move funds from available to locked (rejects frozen accounts). -/
def lockAccount (a : Account) (amt : Nat) : Except TxError Account :=
  if a.frozen then
    Except.error TxError.accountFrozen
  else if amt == 0 then
    Except.error TxError.zeroAmount
  else if a.available < amt then
    Except.error TxError.insufficientAvailable
  else
    Except.ok { a with available := a.available - amt, locked := a.locked + amt }

/-- Release between two accounts: move locked funds of `src` to available of `dst`. -/
def releaseAccounts (src dst : Account) (amt : Nat) : Except TxError (Account × Account) :=
  if src.frozen then
    Except.error TxError.accountFrozen
  else if amt == 0 then
    Except.error TxError.zeroAmount
  else if src.locked < amt then
    Except.error TxError.insufficientLocked
  else
    Except.ok ({ src with locked := src.locked - amt }, { dst with available := dst.available + amt })

/-- Refund: return locked funds to the owner (succeeds even on frozen accounts). -/
def refundAccount (a : Account) (amt : Nat) : Except TxError Account :=
  if amt == 0 then
    Except.error TxError.zeroAmount
  else if a.locked < amt then
    Except.error TxError.insufficientLocked
  else
    Except.ok { a with available := a.available + amt, locked := a.locked - amt }

/-- Apply a single transaction to the ledger. -/
def applyTx (L : Ledger) (tx : Tx) : Except TxError Ledger :=
  match tx with
  | Tx.deposit id amt =>
      match depositAccount (getAccount L id) amt with
      | Except.ok a => Except.ok (setAccount L id a)
      | Except.error e => Except.error e
  | Tx.lock id amt =>
      match lockAccount (getAccount L id) amt with
      | Except.ok a => Except.ok (setAccount L id a)
      | Except.error e => Except.error e
  | Tx.release srcId dstId amt =>
      if srcId == dstId then
        -- Self-release: transfer locked -> available on the SINGLE account,
        -- strictly conserving total supply (no double counting / overwriting).
        let a := getAccount L srcId
        if a.frozen then
          Except.error TxError.accountFrozen
        else if amt == 0 then
          Except.error TxError.zeroAmount
        else if a.locked < amt then
          Except.error TxError.insufficientLocked
        else
          Except.ok
            (setAccount L srcId { a with available := a.available + amt, locked := a.locked - amt })
      else
        match releaseAccounts (getAccount L srcId) (getAccount L dstId) amt with
        | Except.ok (src', dst') =>
            Except.ok (setAccount (setAccount L srcId src') dstId dst')
        | Except.error e => Except.error e
  | Tx.refund id amt =>
      match refundAccount (getAccount L id) amt with
      | Except.ok a => Except.ok (setAccount L id a)
      | Except.error e => Except.error e
  | Tx.setFreeze id flag =>
      let a := getAccount L id
      Except.ok (setAccount L id { a with frozen := flag })

/-- Apply transactions sequentially; the first error aborts the whole batch
    (all-or-nothing atomicity: on error no partial state is returned). -/
def applyBatch : Ledger → List Tx → Except TxError Ledger
  | L, [] => Except.ok L
  | L, tx :: rest =>
      match applyTx L tx with
      | Except.ok L' => applyBatch L' rest
      | Except.error e => Except.error e

/-- Sum of `total` over the given ids. -/
def totalBalance (L : Ledger) (ids : List String) : Nat :=
  ids.foldl (fun acc id => acc + (getAccount L id).total) 0

/-!
# Soundness theorems
-/

/-- The first theorem: locking conserves an account's total. -/
theorem lockAccount_total_eq (a a' : Account) (amt : Nat)
    (h : lockAccount a amt = Except.ok a') : a'.total = a.total := by
  simp only [lockAccount] at h
  split at h
  · cases h
  · split at h
    · cases h
    · split at h
      · cases h
      · rw [Except.ok.injEq] at h
        obtain rfl := h
        simp [Account.total]
        omega

/-- The second theorem: a release conserves the combined total of both accounts. -/
theorem releaseAccounts_pair_total_eq (src dst src' dst' : Account) (amt : Nat)
    (h : releaseAccounts src dst amt = Except.ok (src', dst')) :
    src'.total + dst'.total = src.total + dst.total := by
  simp only [releaseAccounts] at h
  split at h
  · cases h
  · split at h
    · cases h
    · split at h
      · cases h
      · rw [Except.ok.injEq, Prod.mk.injEq] at h
        obtain ⟨rfl, rfl⟩ := h
        simp [Account.total]
        omega

/-- The third theorem: frozen accounts always reject a lock attempt. -/
theorem frozen_rejects_lock (a : Account) (amt : Nat) (hf : a.frozen = true) :
    ∃ e, lockAccount a amt = Except.error e :=
  ⟨TxError.accountFrozen, by
    rw [lockAccount]
    rw [show a.frozen = true from hf]
    rfl⟩

/-- The fourth theorem: a failing first transaction makes the whole batch fail. -/
theorem applyBatch_empty_or_step (L : Ledger) (tx : Tx) (rest : List Tx)
    (hErr : ∃ e, applyTx L tx = Except.error e) :
    ∃ e, applyBatch L (tx :: rest) = Except.error e := by
  obtain ⟨e, he⟩ := hErr
  exact ⟨e, by
    show (match applyTx L tx with
          | Except.ok L' => applyBatch L' rest
          | Except.error e => Except.error e) = Except.error e
    rw [he]⟩

end EscrowLedger