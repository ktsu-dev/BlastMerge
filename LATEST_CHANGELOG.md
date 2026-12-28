## v1.13.3 (patch)

Changes since v1.13.2:

- Replace the nested ternary in UnmergedBinaryMessage with statements [patch] (Claude)
- Stop reporting binary or non-UTF-8 versions a batch left alone as merged [patch] (Claude)
- Share one hash-grouping helper between the grouping methods (Claude)
- Test that the console lists an unreadable file it skipped (Claude)
- Build the unreadable-file test paths with native separators (Claude)
- Use Path.Join for the unreadable-file test paths (Claude)
- Skip and list unreadable files in direct compare and iterative merge [patch] (Claude)
- Validate file patterns when a batch is edited or imported [patch] (Claude)
- Report a partial command instead of opening the interactive menu [patch] (Claude)

