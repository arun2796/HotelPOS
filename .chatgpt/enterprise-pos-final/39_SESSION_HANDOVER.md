# 39 Session Handover

**Resume procedure (any new session, any model):**
1. Read 00 (context + env habits), this file, 32 (state), 31 (checklist), then the current phase plan in `plans/`.
2. `git -C C:\a-personal\Project\HotelPOS status` and `git log --oneline -5` — confirm branch
   `feature/enterprise-restaurant-pos-final` and that the last commit matches 32.
3. Continue at 32 "Next action". Do not redo ticked checklist items.

**Model split requested by owner:** planning/audit on Opus 5.5 (done 2026-12-02); implementation on Sonnet 5.5,
phase by phase, executing plan files task by task (superpowers:executing-plans). For phases 7–22, first write the
plan file from the brief in 30 (superpowers:writing-plans), then execute.

**Rules that matter most:** decisions only from 38 (add a row rather than invent); additive migrations with the next
`PhaseNN_` number; failing test first; affected test project while working, all five at phase end; never push, merge
to main, build installers/APK, rotate secrets or touch production without the owner's explicit OK.

**Current position:** Phases 0–2 done (docs only, committed). Next: Phase 2B Task 1.
