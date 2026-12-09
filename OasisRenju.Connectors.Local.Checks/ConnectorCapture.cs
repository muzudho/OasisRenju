using GameOasis.Shared.Gui.Connectors;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using OasisRenju.Connectors.Local.Gui;
using StationeryUI.MonoGame;
using StationeryUI.Windows;

internal sealed class ConnectorCapture : Game
{
    private readonly string output;
    private readonly LocalConnectorGuiModule module;
    private StationeryDrawingTools draw = null!;
    private ScreenCanvas canvas = null!;
    private RenderTarget2D target = null!;
    private int frame;
    private ConnectorCapture(string content, string output,string? dataRoot)
    {
        this.output = Path.GetFullPath(output); Directory.CreateDirectory(this.output);
        Content.RootDirectory = Path.GetFullPath(content);
        _ = new GraphicsDeviceManager(this) { PreferredBackBufferWidth = 1280, PreferredBackBufferHeight = 720 };
        string settings=Path.Combine(this.output,"capture-settings.local.json");
        if(dataRoot is not null)File.WriteAllText(settings,System.Text.Json.JsonSerializer.Serialize(new{leagueEnabled=true,gameOasisDataDirectory=Path.GetFullPath(dataRoot)}));
        module = new(settings);
        module.Initialize(new ConnectorGuiContext
        {
            Drawing = () => draw, DrawBackground = () => draw.FillRectangle(new(0,0,1920,1080), new Color(6,17,28)),
            Clipboard = new Clipboard(), OpenFile = (_, _) => null, Engines = () => [], Entries = () => [], Identities = () => [],
            FindConnector = _ => null, OpenServerSelector = (_, _, _, _) => { }, ReturnToLobby = () => { }, ShowMessage = (_, _) => { }, Log = (_, _) => { },
            RegisterConnection = (_, _, _, _) => { }, CanStart = _ => false, Started = (_, _) => { }
        });
        module.Open();
    }
    public static void Run(string content, string output,string? dataRoot=null)
    {
        Exception? failure = null;
        var thread = new Thread(() => { try { using var game = new ConnectorCapture(content, output,dataRoot); game.Run(); } catch (Exception e) { failure = e; } });
        thread.SetApartmentState(ApartmentState.STA); thread.Start(); thread.Join();
        if (failure is not null) throw new Exception("Connector capture failed", failure);
    }
    protected override void LoadContent()
    {
        canvas = new(GraphicsDevice, Content); draw = new(canvas, new WindowsTextRasterizer());
        target = new(GraphicsDevice, 1920, 1080);
    }
    protected override void Draw(GameTime time)
    {
        GraphicsDevice.SetRenderTarget(target); GraphicsDevice.Clear(Color.Black);
        module.Draw(Point.Zero);
        GraphicsDevice.SetRenderTarget(null);
        using (var file = File.Create(Path.Combine(output, frame == 0 ? "connector.png" : "observer.png"))) target.SaveAsPng(file, target.Width, target.Height);
        if (frame++ == 0) module.OpenConnection(LocalConnectorGuiModule.ConnectionId, true); else Exit();
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing) { module.Dispose(); draw?.Dispose(); canvas?.Dispose(); target?.Dispose(); }
        base.Dispose(disposing);
    }
}
