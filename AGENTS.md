# Project workflow

- Before changing files, create a GitHub issue for the task or use the existing issue that tracks it.
- Create a dedicated branch from the latest origin/main for each issue. Include the issue number and a short description, e.g. feat/12-session-list.
- Keep commits scoped to the issue. Exclude credentials, real database details, trace data, local SDK files and build outputs.
- Run applicable checks. For WPF changes run .\build.ps1 on Windows and report any limitations.
- Push the issue branch and open a pull request into main with a summary, verification results and Closes #<number> in its body.
- Leave the pull request open for review unless the user asks to merge. Do not push changes directly to main.
