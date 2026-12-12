-- M068 (Run 5 review fix round 1, C5: the expiry date of a held receipt line; INV-01 shelf life, INV-23 receiving). Additive only:
-- M001-M067 are not edited. Nothing is deleted and no existing value is rewritten (existing rows keep NULL).
-- 1. app.po_receipt_line.expires_on (date, nullable): the expiry date entered with a received quantity. A line accepted at once posts it on
--    its ledger receive row as before; a HELD line (price variance or over-receipt) now keeps it on the line, so its approval posts the
--    receive row with the same date (and the lot reaches the stock_lot expiry reminder). Written at insert only; the frozen-line rules of
--    M063 are unchanged (the column never changes after the insert).
-- Locks: ADD COLUMN of a nullable column without a default is a catalog-only change (brief ACCESS EXCLUSIVE lock, no table rewrite).

ALTER TABLE app.po_receipt_line ADD COLUMN expires_on date;
