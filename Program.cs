if (args is ["--checks"])
{
    BoardRecord.Check();
    return;
}
string? capture = null;
if (args.Length == 2 && args[0] == "--capture") capture = Path.GetFullPath(args[1]);
else if (args.Length != 0 && args is not ["--demo"])
    throw new ArgumentException("Usage: OasisRenju [--demo | --capture <png> | --checks]");
using var game = new WaterBoardGame(args.Contains("--demo") || capture is not null, capture);
game.Run();
