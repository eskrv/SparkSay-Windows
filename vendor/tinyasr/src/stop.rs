//! Stopping a pass halfway. A session's call lends its [`Stopper`] to the thread it runs on; the long loops of the
//! model ask [`requested`] between their steps and end early. What such a pass returns is not used.

use alloc::sync::Arc;
use core::sync::atomic::{AtomicBool, Ordering};

/// Stops a session from another thread ([`crate::Session::stopper`]).
#[derive(Clone, Default)]
pub struct Stopper(Arc<AtomicBool>);

impl Stopper {
    /// The session's running call returns soon, with no events, and so does every later one.
    pub fn stop(&self) {
        self.0.store(true, Ordering::Relaxed);
    }

    pub fn stopped(&self) -> bool {
        self.0.load(Ordering::Relaxed)
    }
}

pub(crate) use imp::{during, requested};

#[cfg(feature = "std")]
mod imp {
    use super::Stopper;
    use std::cell::RefCell;

    thread_local! {
        /// The stopper of the session whose call runs on this thread.
        static CUR: RefCell<Option<Stopper>> = const { RefCell::new(None) };
    }

    /// Puts the previous stopper back, also when unwinding.
    struct Restore(Option<Stopper>);

    impl Drop for Restore {
        fn drop(&mut self) {
            CUR.with(|c| c.replace(self.0.take()));
        }
    }

    /// Runs `body`; meanwhile [`requested`] on this thread asks `stop`.
    pub fn during<R>(stop: &Stopper, body: impl FnOnce() -> R) -> R {
        let _r = Restore(CUR.with(|c| c.replace(Some(stop.clone()))));
        body()
    }

    /// Whether the pass running on this thread should end now.
    pub fn requested() -> bool {
        CUR.with(|c| c.borrow().as_ref().is_some_and(Stopper::stopped))
    }
}

/// Without std there are no thread-locals: a session is stopped between its frames only.
#[cfg(not(feature = "std"))]
mod imp {
    use super::Stopper;

    pub fn during<R>(_: &Stopper, body: impl FnOnce() -> R) -> R {
        body()
    }

    pub fn requested() -> bool {
        false
    }
}
