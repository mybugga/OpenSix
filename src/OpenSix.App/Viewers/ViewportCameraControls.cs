using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using OpenSix.App.Services;

namespace OpenSix.App.Viewers;

sealed class ViewportCameraControls
{
    readonly Window window;
    readonly FrameworkElement host;
    readonly PerspectiveCamera camera;
    readonly ComboBox mode;
    readonly bool adaptiveClipping;
    readonly HashSet<Key> heldKeys = [];
    Key forwardKey = Key.W;
    Key leftKey = Key.A;
    TimeSpan? lastFrame;
    MouseButton? dragButton;
    Point lastMouse;
    Point3D target;
    Point3D freePosition;
    double yaw = -45, pitch = 25, distance = 5;
    double? adoptedRoll;
    double travelSpeed = 3;
    bool framed;

    public ViewportCameraControls(Window window, FrameworkElement host, PerspectiveCamera camera, ComboBox mode,
        bool freeCamera, bool adaptiveClipping = false)
    {
        this.window = window;
        this.host = host;
        this.camera = camera;
        this.mode = mode;
        this.adaptiveClipping = adaptiveClipping;
        FreeCamera = freeCamera;
        mode.SelectedIndex = freeCamera ? 1 : 0;
        mode.SelectionChanged += ChangeMode;
        mode.DropDownClosed += (_, _) => host.Focus();
        host.PreviewKeyDown += KeyDown;
        host.PreviewKeyUp += KeyUp;
        host.LostKeyboardFocus += (_, _) => StopKeyboard();
        host.MouseDown += MouseDown;
        host.MouseUp += MouseUp;
        host.MouseMove += MouseMove;
        host.MouseWheel += MouseWheel;
        host.LostMouseCapture += (_, _) => dragButton = null;
        window.Deactivated += (_, _) => StopInput();
        window.Closed += (_, _) => StopInput();
    }

    public event Action<bool>? ModeChanged;
    public event Action? HelpChanged;

    /// <summary>The user moved the view.</summary>
    public event Action? Moved;
    public bool FreeCamera { get; private set; }

    /// <summary>How far ahead what the view goes round is.</summary>
    public double Distance => distance;

    public const string Shortcuts = "C switches camera mode. Shift moves faster and Ctrl moves slowly.";

    public string KeyboardHelp => FreeCamera
        ? $"Move with {forwardKey} {leftKey} S D, arrows or numpad 8 2 4 6"
        : $"Orbit with {forwardKey} {leftKey} S D or the arrow keys";

    public string MouseHelp => FreeCamera
        ? "Left drag to look · Right drag to pan · Wheel to move"
        : "Left drag to rotate · Right drag to pan · Wheel to zoom";

    public void SetLayout(CameraKeyboardLayout layout)
    {
        var forward = layout == CameraKeyboardLayout.Azerty ? Key.Z : Key.W;
        if (forwardKey != forward)
            StopKeyboard();
        forwardKey = forward;
        leftKey = layout == CameraKeyboardLayout.Azerty ? Key.Q : Key.A;
        UpdateHelp();
    }

    public void Frame(Point3D center, double frameDistance)
    {
        if (adoptedRoll != null)
        {
            adoptedRoll = null;
            camera.UpDirection = new Vector3D(0, 0, 1);
        }
        target = center;
        distance = frameDistance;
        travelSpeed = frameDistance * 0.65;
        yaw = -45;
        pitch = 25;
        freePosition = target + CameraOffset();
        framed = true;
        UpdateCamera();
    }

    /// <param name="ahead">How far ahead of the source what the view then goes round is; as far as before when not given.</param>
    internal void AdoptView(PerspectiveCamera source, double? ahead = null)
    {
        var back = -source.LookDirection;
        if (!double.IsFinite(back.LengthSquared) || back.LengthSquared <= 0)
            return;
        back.Normalize();
        distance = ahead ?? distance;
        StopInput();
        yaw = Math.Atan2(back.Y, back.X) * 180 / Math.PI;
        pitch = Math.Asin(Math.Clamp(back.Z, -1, 1)) * 180 / Math.PI;
        var (right, up) = RollBasis(back);
        adoptedRoll = Math.Atan2(Vector3D.DotProduct(source.UpDirection, right), Vector3D.DotProduct(source.UpDirection, up));
        freePosition = source.Position;
        target = source.Position - back * distance;
        framed = true;
        UpdateCamera();
    }

    void UpdateHelp()
    {
        AutomationProperties.SetHelpText(host, KeyboardHelp + ". " + Shortcuts);
        HelpChanged?.Invoke();
    }

    void ChangeMode(object sender, SelectionChangedEventArgs e)
    {
        bool useFree = mode.SelectedIndex == 1;
        if (mode.SelectedIndex < 0 || useFree == FreeCamera)
            return;
        StopInput();
        FreeCamera = useFree;
        if (useFree)
            freePosition = camera.Position;
        UpdateCamera();
        ModeChanged?.Invoke(useFree);
        UpdateHelp();
    }

    Vector3D CameraOffset()
    {
        double y = yaw * Math.PI / 180;
        double p = pitch * Math.PI / 180;
        return new Vector3D(Math.Cos(p) * Math.Cos(y), Math.Cos(p) * Math.Sin(y), Math.Sin(p)) * distance;
    }

    void UpdateCamera()
    {
        var offset = CameraOffset();
        camera.Position = FreeCamera ? freePosition : target + offset;
        camera.LookDirection = -offset;
        if (adoptedRoll is double roll)
        {
            var (right, up) = RollBasis(offset / distance);
            camera.UpDirection = up * Math.Cos(roll) + right * Math.Sin(roll);
        }
        camera.NearPlaneDistance = Math.Max(adaptiveClipping ? 0.0001 : 0.01, distance / 1000);
        if (adaptiveClipping)
            camera.FarPlaneDistance = Math.Max(distance * 100, (camera.Position - target).Length + distance * 4);
    }

    (Vector3D Right, Vector3D Up) RollBasis(Vector3D back)
    {
        double radians = yaw * Math.PI / 180;
        var right = new Vector3D(-Math.Sin(radians), Math.Cos(radians), 0);
        return (right, Vector3D.CrossProduct(back, right));
    }

    (Vector3D Forward, Vector3D Right, Vector3D Up) CameraBasis()
    {
        var forward = camera.LookDirection;
        forward.Normalize();
        var right = Vector3D.CrossProduct(forward, camera.UpDirection);
        right.Normalize();
        return (forward, right, Vector3D.CrossProduct(right, forward));
    }

    void MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!framed || dragButton != null || e.ChangedButton is not (MouseButton.Left or MouseButton.Right or MouseButton.Middle))
            return;
        host.Focus();
        if (!host.CaptureMouse())
            return;
        dragButton = e.ChangedButton;
        lastMouse = e.GetPosition(host);
        e.Handled = true;
    }

    void MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (dragButton != e.ChangedButton)
            return;
        dragButton = null;
        host.ReleaseMouseCapture();
        e.Handled = true;
    }

    void MouseMove(object sender, MouseEventArgs e)
    {
        if (dragButton == null)
            return;
        var position = e.GetPosition(host);
        var delta = position - lastMouse;
        lastMouse = position;
        if (dragButton == MouseButton.Left)
        {
            yaw -= delta.X * 0.4;
            pitch = Math.Clamp(pitch + delta.Y * 0.4, -89, 89);
        }
        else
        {
            var (_, right, up) = CameraBasis();
            var pan = (-right * delta.X + up * delta.Y) * (distance * 0.0015);
            if (FreeCamera)
                freePosition += pan;
            else
                target += pan;
        }
        UpdateCamera();
        Moved?.Invoke();
    }

    void MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (!framed)
            return;
        double steps = (double)e.Delta / Mouse.MouseWheelDeltaForOneLine;
        if (FreeCamera)
            freePosition += CameraBasis().Forward * (travelSpeed * 0.25 * steps * SpeedFactor());
        else
            distance = Math.Clamp(distance * Math.Pow(0.85, steps), 0.01, 1e8);
        UpdateCamera();
        Moved?.Invoke();
        e.Handled = true;
    }

    void KeyDown(object sender, KeyEventArgs e)
    {
        var modifiers = Keyboard.Modifiers;
        if (modifiers == ModifierKeys.None && e.Key == Key.Escape)
        {
            e.Handled = true;
            window.Close();
            return;
        }
        if (!framed || (modifiers & (ModifierKeys.Alt | ModifierKeys.Windows)) != 0)
            return;
        if (e.Key == Key.C && modifiers == ModifierKeys.None)
        {
            e.Handled = true;
            if (!e.IsRepeat)
                mode.SelectedIndex = FreeCamera ? 0 : 1;
            return;
        }

        bool move = e.Key is Key.Up or Key.Down or Key.Left or Key.Right or Key.S or Key.D ||
            e.Key == forwardKey || e.Key == leftKey ||
            (FreeCamera && e.Key is Key.NumPad8 or Key.NumPad2 or Key.NumPad4 or Key.NumPad6);
        if (!move)
            return;
        e.Handled = true;
        if (heldKeys.Add(e.Key) && heldKeys.Count == 1)
            CompositionTarget.Rendering += MoveByKeyboard;
    }

    void KeyUp(object sender, KeyEventArgs e)
    {
        if (!heldKeys.Remove(e.Key))
            return;
        e.Handled = true;
        if (heldKeys.Count == 0)
            StopKeyboard();
    }

    void StopKeyboard()
    {
        CompositionTarget.Rendering -= MoveByKeyboard;
        heldKeys.Clear();
        lastFrame = null;
    }

    void StopInput()
    {
        StopKeyboard();
        dragButton = null;
        if (host.IsMouseCaptured)
            host.ReleaseMouseCapture();
    }

    void MoveByKeyboard(object? sender, EventArgs e)
    {
        var time = ((RenderingEventArgs)e).RenderingTime;
        double seconds = lastFrame is { } previous ? Math.Clamp((time - previous).TotalSeconds, 0, 0.05) : 1.0 / 60;
        lastFrame = time;
        if (seconds == 0)
            return;

        int horizontal = Held(Key.Right, Key.D, FreeCamera ? Key.NumPad6 : Key.None) -
            Held(Key.Left, leftKey, FreeCamera ? Key.NumPad4 : Key.None);
        int vertical = Held(Key.Up, forwardKey) - Held(Key.Down, Key.S);
        int elevation = FreeCamera ? Held(Key.NumPad8) - Held(Key.NumPad2) : 0;
        if (horizontal == 0 && vertical == 0 && elevation == 0)
            return;

        double interval = seconds * SpeedFactor();
        if (FreeCamera)
        {
            var (forward, right, up) = CameraBasis();
            freePosition += (forward * vertical + right * horizontal + up * elevation) * (travelSpeed * interval);
        }
        else
        {
            double angle = interval * 65;
            yaw = (yaw + horizontal * angle) % 360;
            pitch = Math.Clamp(pitch + vertical * angle, -89, 89);
        }
        UpdateCamera();
        Moved?.Invoke();
    }

    static double SpeedFactor()
    {
        var modifiers = Keyboard.Modifiers;
        return modifiers.HasFlag(ModifierKeys.Shift) ? 5 : modifiers.HasFlag(ModifierKeys.Control) ? 0.05 : 1;
    }

    int Held(Key key, Key alternate = Key.None, Key numpad = Key.None) =>
        heldKeys.Contains(key) || heldKeys.Contains(alternate) || heldKeys.Contains(numpad) ? 1 : 0;
}
