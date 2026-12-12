-- M112 (Run 9 Gate 4 fix loop, finding L3; migration range M110 to M119). Additive only: one privilege change; no table, column, constraint,
-- function body or trigger changes, no row is read or rewritten.
-- app.record_is_closed(text, uuid) (M100, SECURITY INVOKER, called by the timed entry trigger) was granted to ww_app without the REVOKE FROM
-- PUBLIC that the other Run 9 functions carry. A new function is executable by PUBLIC by default, so the revoke brings it to the same
-- convention: ww_app keeps its explicit grant (M100), the owner keeps its own right, no other role gains or keeps one through PUBLIC.
-- Locks: none on any table (a catalog update of the function's ACL only).

REVOKE EXECUTE ON FUNCTION app.record_is_closed(text, uuid) FROM PUBLIC;
