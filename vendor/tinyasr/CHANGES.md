# Changes from upstream

This is a modified copy of [tinyasr](https://github.com/dkaraush/tinyasr) at commit `5144cc9dc6251fc6f451d59f3431e1664ab07fc3` (2026-12-02), changed for SparkSay under the same license, GPL-3.0-or-later. The web demo (`web/`), the model files (`models/`) and `.gitignore` are left out. Files not named here are the same as upstream, byte for byte.

## 2026-12-05

- `Cargo.toml`: also builds a dynamic library (`cdylib`). `Cargo.lock` added.
- `src/lib.rs`, `src/session.rs`: with several languages, a live session compares them at most every 2 s of audio and at the end instead of on every re-decode, favours the current and the start language, and switches only when two comparisons in a row agree.

## 2026-12-23

- `src/session.rs`: the open region stays bounded when the model writes few words or none for what the voice detector takes for speech (several voices at once, say), and in a long silence. Before, it was decoded again from its start each time, ever longer. A sentence that follows such audio is no longer cut in two.
- `src/session.rs`: a language that wrote no words is not switched to.
- `src/stop.rs` (new), `src/session.rs`, `src/model.rs`, `src/lib.rs`, `src/ffi.rs`, `include/tinyasr.h`: a session can be stopped from another thread (`Session::stopper`, `tinyasr_session_abort`).
- `src/session.rs`, `src/ffi.rs`, `include/tinyasr.h`: how much audio a session holds (`Session::kept`, `tinyasr_session_kept`).
- `.cargo/config.toml` (new): the Windows library carries the C runtime instead of needing it installed.
- `include/tinyasr.h`: the comment on choosing the language describes what this copy does. `README.md`: a link to this file.
