# eco-development

**Deferred proposal · 30 December 2026**

Keep the current apps on `main` for fixes and releases. The repository was at
`0a5ed27` (v1.0.2 Beta) when this plan was recorded. No preview branch,
worktree or tag has been created as part of this note.

## Where to resume

1. Start from the latest tested maintenance commit. Record its exact commit
   and release builds, then tag that baseline. Preserve any local design
   references separately. In particular, Git ignores the interactive mockups
   in `mockups/` and `artifacts/`.
2. Create a sibling Git worktree named `KinBridge-Ecosystem` on a new
   `development/ecosystem` branch at that commit. Both trees start with the
   same tracked code and history. Ship fixes on `main` and bring applicable
   commits into the preview with cherry-picks or reviewed merges.
3. Isolate the preview before running it alongside existing installations.
   A separate source directory alone does not isolate Windows resources.

## First milestone — isolation

Give preview builds their own app names, installation paths, installer IDs,
startup entries, shortcuts, single-instance locks, process discovery, sensor
endpoints, update channel and build output. Keep configuration, themes, peer
manifests, power state, backups and WebView data under a separate preview
profile. Give the preview its own pipe prefix. Keep automatic startup, taskbar
replacement and changes to desktop files off during initial testing.

Use the existing `KinBridgeNode` base directory and pipe prefix parameters.
The temporary nodes in `VerifyKinBridgeAndKinDeck` illustrate this separation.
Check direct file access and executable lookup as well as message routing.
Verify that installing, running, updating and removing a preview cannot
overwrite, launch, stop or reconfigure the maintained apps.

## Product direction

- KinBar, KinDeck and KinPulse each work alone. KinBridge and KinStudio
  remain optional. Each app keeps local settings and its last usable theme.
- Distinguish absent, installed but stopped, running and incompatible apps.
  Advertise supported actions and show integrations only when usable.
- Build on existing local messaging and shared UI tokens. Explore KinBar to
  KinDeck shortcuts, KinPulse metrics in KinBar and optional KinDeck widgets.
- After standalone behaviour is reliable, explore shared shape and motion
  preferences, per-fence overrides, sculpted edge tabs and a Prism panel
  that expands from the centre capsule. Respect reduced motion.
- Offer an explicit import from a backup with rollback. Keep the original
  data intact until the user chooses to migrate.

## Release checks

Exercise each app alone, every pair and all three together, each with and
without KinBridge (14 configurations). Include stopped peers, restarts,
incompatible versions, partial updates, uninstall and restoration. Confirm
that maintenance builds still work after the preview has been removed.
