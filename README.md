# Introduction
Stateflows is a .NET framework for building stateful applications with executable state machines, data-flow activities, actions, and entities. Model business lifecycles, coordinate concurrent work, and process live streams through typed, testable C# APIs. Run locally or scale with Orleans, with persistence, messaging, and observability integrated into your behaviors.

# Getting Started
Go to [Stateflows homepage](https://www.stateflows.net) to learn more.

# Agent skill
The [Stateflows skill](.github/skills/stateflows/SKILL.md) helps compatible coding
agents design, implement, and test Stateflows applications. It directs agents to
check the project's installed version and existing patterns before suggesting APIs.

To use it across projects with GitHub Copilot, copy the `stateflows` skill folder
from a checkout of this repository into your personal skills directory. From the
repository root in PowerShell:

```powershell
New-Item -ItemType Directory -Force "$HOME\.copilot\skills" | Out-Null
Copy-Item -Recurse .\.github\skills\stateflows "$HOME\.copilot\skills\"
```

These commands assume there is not already a `stateflows` folder in the destination.
Review and update an existing copy separately. For other agents and installation
options, consult their documentation. See also the
[GitHub Copilot agent skills guide](https://docs.github.com/copilot/how-tos/use-copilot-agents/coding-agent/create-skills).