namespace EscrowLedger

structure Account where
  available : Nat
  locked : Nat
  frozen : Bool
  deriving DecidableEq, Repr

def Account.total (a : Account) : Nat :=
  a.available + a.locked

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

def emptyAccount : Account := { available := 0, locked := 0, frozen := false }

def getAccount (L : Ledger) (id : String) : Account :=
  match List.find? (fun p => p.1 = id) L with
  | some (_, a) => a
  | none => emptyAccount

def setAccount (L : Ledger) (id : String) (a : Account) : Ledger :=
  let updated : Ledger := L.filter fun p => p.1 ≠ id
  (id, a) :: updated

def depositAccount (a : Account) (amt : Nat) : Except TxError Account :=
  if amt = 0 then Except.error TxError.zeroAmount
  else Except.ok { a with available := a.available + amt }

def lockAccount (a : Account) (amt : Nat) : Except TxError Account :=
  match a.frozen with
  | true => Except.error TxError.accountFrozen
  | false =>
      if amt = 0 then Except.error TxError.zeroAmount
      else if a.available < amt then Except.error TxError.insufficientAvailable
      else Except.ok { a with available := a.available - amt, locked := a.locked + amt }

def releaseAccounts (src dst : Account) (amt : Nat) : Except TxError (Account × Account) :=
  match src.frozen with
  | true => Except.error TxError.accountFrozen
  | false =>
      if amt = 0 then Except.error TxError.zeroAmount
      else if src.locked < amt then Except.error TxError.insufficientLocked
      else
        let src' : Account := { src with locked := src.locked - amt }
        let dst' : Account := { dst with available := dst.available + amt }
        Except.ok (src', dst')

def refundAccount (a : Account) (amt : Nat) : Except TxError Account :=
  if amt = 0 then Except.error TxError.zeroAmount
  else if a.locked < amt then Except.error TxError.insufficientLocked
  else Except.ok { a with available := a.available + amt, locked := a.locked - amt }

def applyTx (L : Ledger) (tx : Tx) : Except TxError Ledger :=
  match tx with
  | Tx.deposit acct amt =>
      let a := getAccount L acct
      match depositAccount a amt with
      | Except.ok a' => Except.ok (setAccount L acct a')
      | Except.error e => Except.error e
  | Tx.lock acct amt =>
      let a := getAccount L acct
      match lockAccount a amt with
      | Except.ok a' => Except.ok (setAccount L acct a')
      | Except.error e => Except.error e
  | Tx.release src dst amt =>
      if src = dst then
        let a := getAccount L src
        match refundAccount a amt with
        | Except.ok a' => Except.ok (setAccount L src a')
        | Except.error e => Except.error e
      else
        let srcAcc := getAccount L src
        let dstAcc := getAccount L dst
        match releaseAccounts srcAcc dstAcc amt with
        | Except.ok (src', dst') =>
            let L' := setAccount L src src'
            let L'' := setAccount L' dst dst'
            Except.ok L''
        | Except.error e => Except.error e
  | Tx.refund acct amt =>
      let a := getAccount L acct
      match refundAccount a amt with
      | Except.ok a' => Except.ok (setAccount L acct a')
      | Except.error e => Except.error e
  | Tx.setFreeze acct flag =>
      let a := getAccount L acct
      let a' : Account := { a with frozen := flag }
      Except.ok (setAccount L acct a')

partial def applyBatch (L : Ledger) (txs : List Tx) : Except TxError Ledger :=
  match txs with
  | [] => Except.ok L
  | t :: ts =>
      match applyTx L t with
      | Except.ok L' => applyBatch L' ts
      | Except.error e => Except.error e

def totalBalance (L : Ledger) (ids : List String) : Nat :=
  ids.foldl (fun acc id => acc + (getAccount L id).total) 0

-- Theorems

theorem lockAccount_total_eq (a a' : Account) (amt : Nat) (h : lockAccount a amt = Except.ok a') : a'.total = a.total := by
  -- destruct a to expose fields
  cases a with
  | mk avail locked frozen =>
      -- rewrite h with this a
      change lockAccount { available := avail, locked := locked, frozen := frozen } amt = Except.ok a' at h
      cases frozen
  <;> simp [lockAccount, Account.total] at h
  <;> cases h
  <;> simp [Account.total]

theorem releaseAccounts_pair_total_eq (src dst src' dst' : Account) (amt : Nat) (h : releaseAccounts src dst amt = Except.ok (src', dst')) : src'.total + dst'.total = src.total + dst.total := by
  cases src with
  | mk srcAvail srcLocked srcFrozen =>
      cases dst with
      | mk dstAvail dstLocked dstFrozen =>
          change releaseAccounts { available := srcAvail, locked := srcLocked, frozen := srcFrozen } { available := dstAvail, locked := dstLocked, frozen := dstFrozen } amt = Except.ok (src', dst') at h
          cases srcFrozen
          <;> simp [releaseAccounts, Account.total] at h
          <;> cases h
          <;> simp [Account.total]

theorem frozen_rejects_lock (a : Account) (amt : Nat) (hf : a.frozen = true) : ∃ e, lockAccount a amt = Except.error e := by
  have : lockAccount a amt = Except.error TxError.accountFrozen := by
    -- use hf to rewrite
    simp [lockAccount, hf] at *
  exact ⟨TxError.accountFrozen, this⟩

theorem applyBatch_empty_or_step (L : Ledger) (tx : Tx) (rest : List Tx) (hErr : ∃ e, applyTx L tx = Except.error e) : ∃ e, applyBatch L (tx :: rest) = Except.error e := by
  rcases hErr with ⟨e, h⟩
  refine ⟨e, ?_⟩
  -- unfold applyBatch
  simp [applyBatch, h]

end EscrowLedger
