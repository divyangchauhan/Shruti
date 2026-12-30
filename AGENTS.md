# Verify Shruti before opening a PR

Before opening a PR that changes how the Windows app looks or works, you must use the [verify-shruti skill](.agents/skills/verify-shruti/SKILL.md). This includes draft PRs. Documentation-only changes are exempt from app verification. Keep running the [build and test checks](README.md#build-and-test) as well.

1. Build the code you intend to submit. Launch Shruti in an isolated instance and run `doctor` to confirm the build and data directory.
2. Follow the [feature map](.agents/skills/verify-shruti/features/README.md) to exercise each affected user journey. If a recipe is missing, use the skill to test the changed behavior directly.
3. Save the screenshots, UI Automation snapshots or runtime logs required by the skill under `artifacts/verify-shruti/<run-id>/`. Always run `cleanup` in a `finally` block.
4. In the PR description, state what you tested, what you observed and where you saved the evidence. Identify any failed or unverified steps.

If any affected journey fails or you cannot verify it, stop before opening the PR. Fix the issue and rerun verification. If a blocker remains, report it and open the PR only if the user explicitly authorizes proceeding despite that blocker.
