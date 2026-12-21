# Project workflow

- The coordinator manages issues, branches, delegation, review, verification and pull requests. The coordinator delegates ALL implementation, test authorship and fixes to implementers.
- Before changing files, create a GitHub issue for the task or use the existing issue that tracks it.
- Create a dedicated branch from the latest origin/main for each issue. Include the issue number and a short description, e.g. feat/12-session-list.
- Keep commits scoped to the issue. Exclude credentials, real database details, trace data, local SDK files and build outputs.
- Never include private data or credentials in briefs, fixtures or reviews.
- Run applicable checks and report the checks performed, their results, and any limitations. For WPF changes run .\build.ps1 on Windows and report any limitations.
- Push the issue branch and open a pull request into main with a summary, verification results and Closes #<number> in its body.
- Leave the pull request open for review unless the owner explicitly approves the merge. Do not push changes directly to main.
