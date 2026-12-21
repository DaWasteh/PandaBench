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

def emptyAccount : Account :=
  { available := 0, locked := 0, frozen := false }

def getAccount : Ledger → String → Account
  | [], _ => emptyAccount
  | (id, a) :: rest, target => if id = target then a else getAccount rest target

def setAccount : Ledger → String → Account → Ledger
  | [], id, a => [(id, a)]
  | (id', a') :: rest, id, a =>
      if id' = id then (id, a) :: rest else (id', a') :: setAccount rest id a

def depositAccount (a : Account) (amt : Nat) : Except TxError Account :=
  if amt = 0 then
    Except.error TxError.zeroAmount
  else
    Except.ok { a with available := a.available + amt }

def lockAccount (a : Account) (amt : Nat) : Except TxError Account :=
  if a.frozen = true then
    Except.error TxError.accountFrozen
  else if amt = 0 then
    Except.error TxError.zeroAmount
  else if a.available < amt then
    Except.error TxError.insufficientAvailable
  else
    Except.ok { a with available := a.available - amt, locked := a.locked + amt }

def releaseAccounts (src dst : Account) (amt : Nat) : Except TxError (Account × Account) :=
  if src.frozen = true then
    Except.error TxError.accountFrozen
  else if amt = 0 then
    Except.error TxError.zeroAmount
  else if src.locked < amt then
    Except.error TxError.insufficientLocked
  else
    Except.ok ({ src with locked := src.locked - amt },
               { dst with available := dst.available + amt })

def refundAccount (a : Account) (amt : Nat) : Except TxError Account :=
  if amt = 0 then
    Except.error TxError.zeroAmount
  else if a.locked < amt then
    Except.error TxError.insufficientLocked
  else
    Except.ok { a with available := a.available + amt, locked := a.locked - amt }

def applyTx (L : Ledger) (tx : Tx) : Except TxError Ledger :=
  match tx with
  | Tx.deposit acct amt =>
      match depositAccount (getAccount L acct) amt with
      | Except.error e => Except.error e
      | Except.ok a' => Except.ok (setAccount L acct a')
  | Tx.lock acct amt =>
      match lockAccount (getAccount L acct) amt with
      | Except.error e => Except.error e
      | Except.ok a' => Except.ok (setAccount L acct a')
  | Tx.release srcId dstId amt =>
      if srcId = dstId then
        let src := getAccount L srcId
        if src.frozen = true then
          Except.error TxError.accountFrozen
        else if amt = 0 then
          Except.error TxError.zeroAmount
        else if src.locked < amt then
          Except.error TxError.insufficientLocked
        else
          Except.ok (setAccount L srcId
            { src with available := src.available + amt, locked := src.locked - amt })
      else
        match releaseAccounts (getAccount L srcId) (getAccount L dstId) amt with
        | Except.error e => Except.error e
        | Except.ok (src', dst') => Except.ok (setAccount (setAccount L srcId src') dstId dst')
  | Tx.refund acct amt =>
      match refundAccount (getAccount L acct) amt with
      | Except.error e => Except.error e
      | Except.ok a' => Except.ok (setAccount L acct a')
  | Tx.setFreeze acct flag =>
      Except.ok (setAccount L acct { getAccount L acct with frozen := flag })

def applyBatch : Ledger → List Tx → Except TxError Ledger
  | L, [] => Except.ok L
  | L, tx :: rest =>
      match applyTx L tx with
      | Except.error e => Except.error e
      | Except.ok L' => applyBatch L' rest

def totalBalance : Ledger → List String → Nat
  | _, [] => 0
  | L, id :: rest => (getAccount L id).total + totalBalance L rest

theorem lockAccount_total_eq (a a' : Account) (amt : Nat)
    (h : lockAccount a amt = Except.ok a') : a'.total = a.total := by
  by_cases hf : a.frozen = true
  · simp [lockAccount, hf] at h
  by_cases h0 : amt = 0
  · simp [lockAccount, hf, h0] at h
  by_cases hlt : a.available < amt
  · simp [lockAccount, hf, h0, hlt] at h
  · have hle : amt ≤ a.available := by omega
    simp [lockAccount, hf, h0, hlt] at h
    subst h
    simp only [Account.total]
    omega

theorem releaseAccounts_pair_total_eq (src dst src' dst' : Account) (amt : Nat)
    (h : releaseAccounts src dst amt = Except.ok (src', dst')) :
    src'.total + dst'.total = src.total + dst.total := by
  by_cases hf : src.frozen = true
  · simp [releaseAccounts, hf] at h
  by_cases h0 : amt = 0
  · simp [releaseAccounts, hf, h0] at h
  by_cases hlt : src.locked < amt
  · simp [releaseAccounts, hf, h0, hlt] at h
  · have hle : amt ≤ src.locked := by omega
    simp [releaseAccounts, hf, h0, hlt] at h
    obtain ⟨hSrc, hDst⟩ := h
    subst hSrc
    subst hDst
    simp only [Account.total]
    omega

theorem frozen_rejects_lock (a : Account) (amt : Nat) (hf : a.frozen = true) :
    ∃ e, lockAccount a amt = Except.error e := by
  exact ⟨TxError.accountFrozen, by simp [lockAccount, hf]⟩

theorem applyBatch_empty_or_step (L : Ledger) (tx : Tx) (rest : List Tx)
    (hErr : ∃ e, applyTx L tx = Except.error e) :
    ∃ e, applyBatch L (tx :: rest) = Except.error e := by
  obtain ⟨e, he⟩ := hErr
  refine ⟨e, ?_⟩
  simp [applyBatch, he]

end EscrowLedger
