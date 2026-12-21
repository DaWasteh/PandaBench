import EscrowLedger

open EscrowLedger

#check @lockAccount_total_eq
#check @releaseAccounts_pair_total_eq
#check @frozen_rejects_lock
#check @applyBatch_empty_or_step

def smokeLedger : Except TxError Ledger :=
  applyBatch [] [
    Tx.deposit "alice" 500,
    Tx.lock "alice" 200,
    Tx.release "alice" "bob" 150
  ]

#guard match smokeLedger with
  | Except.ok L => (getAccount L "alice").available == 300 && (getAccount L "alice").locked == 50 && (getAccount L "bob").available == 150
  | Except.error _ => false
