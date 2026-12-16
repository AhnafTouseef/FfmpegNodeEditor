// Run all tests:           dotnet run --project tests/NodeEditor.Tests
// Run matching tests only: dotnet run --project tests/NodeEditor.Tests -- Compiler
// Keep settings and saved groups made by tests out of the real user profile.
Environment.SetEnvironmentVariable("FFMPEG_NODE_EDITOR_DATA", Path.Combine(Path.GetTempPath(), "ffne-engine-tests-" + Guid.NewGuid().ToString("N")));
return Xunit.MiniRunner.Run(typeof(Xunit.MiniRunner).Assembly, args.FirstOrDefault());
