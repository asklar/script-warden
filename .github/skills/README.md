# WinUI skills

These repository-local skills are unmodified copies from
[Microsoft's WinApp CLI WinUI plugin](https://github.com/microsoft/winappCli/tree/3b88d8241d80e47b375981571052a2b98f47fbee/plugins/winui/agent-plugin/skills),
pinned to commit `3b88d8241d80e47b375981571052a2b98f47fbee`.
Their MIT license is preserved in [LICENSE.winappCli](LICENSE.winappCli).

| Skill | Use |
|---|---|
| [winui-design](winui-design/SKILL.md) | Before changing XAML, navigation, controls, layout, themes, or accessibility |
| [winui-code-review](winui-code-review/SKILL.md) | Reviewing the native viewer and its changes |
| [winui-ui-testing](winui-ui-testing/SKILL.md) | Exercising the running app and reviewing screenshots |

The skills and their bundled references are available from the checkout;
installing the global plugin is not required. The WinApp CLI and other
development tools described by the skills are separate prerequisites.
Other upstream skills mentioned in cross-references, such as setup and packaging,
are not vendored here.

To update, select an upstream commit and copy these three complete skill
directories and the upstream `LICENSE` file from that revision. Preserve
upstream content, verify its Git blob hashes, and update the revision and link
above together. Keep repository-specific requirements in the viewer's
[AGENTS.md](../../src/ScriptWarden.Viewer/AGENTS.md), not in the vendored skills.
