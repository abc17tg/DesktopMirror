using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using Timer = System.Windows.Forms.Timer;

namespace DesktopMirror
{
    public partial class DesktopMirrorForm : Form
    {
        // --- Win32 imports & constants ---
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdcBlt, uint nFlags);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr FindWindow(string lpClassName, string lpWindowName);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr childAfter, string lpszClass, string lpszWindow);
        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll")]
        private static extern bool ScreenToClient(IntPtr hWnd, ref POINT lpPoint);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool PostMessage(IntPtr hWnd, uint Msg, UIntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr GetShellWindow();

        // for getting the wallpaper path
        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern bool SystemParametersInfo(int uAction, int uParam, StringBuilder lpvParam, int fuWinIni);
        private const int SPI_GETDESKWALLPAPER = 0x0073;
        private const int MAX_PATH = 260;

        private const uint WM_MOUSEMOVE = 0x0200;
        private const uint WM_LBUTTONDOWN = 0x0201;
        private const uint WM_LBUTTONUP = 0x0202;
        private const uint WM_LBUTTONDBLCLK = 0x0203;
        private const uint MK_LBUTTON = 0x0001;

        private const int INTER_CLICK_DELAY_MS = 60;

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int X, Y; public POINT(int x, int y) { X = x; Y = y; } }

        // --- Fields ---
        private Timer m_refreshTimer;
        private PictureBox m_desktopPictureBox;
        private int m_desktopWidth, m_desktopHeight;
        private Bitmap m_cachedWallpaper = null;

        private bool m_isDragging = false;
        private Point m_dragStartPoint;

        // The handle to the desktop list view (SysListView32) that contains icons
        private IntPtr m_desktopListViewHwnd = IntPtr.Zero;
        // The handle of the top-level desktop window we print (could be WorkerW/Progman)
        private IntPtr m_desktopTopHwnd = IntPtr.Zero;

        // Reusable bitmaps for performance (avoid reallocating each capture if sizes match)
        private Bitmap m_reusableIconsBmp = null;
        private Bitmap m_reusableComposedBmp = null;

        private Screen[] m_allScreens = Screen.AllScreens;
        private int m_currentScreenIndex;

        private Timer m_animationTimer;
        private int m_animationPosition;

        public DesktopMirrorForm()
        {
            InitializeComponent();
            m_currentScreenIndex = Array.FindIndex(m_allScreens, s => s.Primary);
            SetupForm();
            FindDesktopHandles();
            StartDesktopCapture();
            m_animationTimer = new Timer();
            m_animationTimer.Interval = 1;
            m_animationTimer.Tick += OnAnimationTimerTick;
            TriggerAnimation();
        }

        private void InitializeComponent()
        {
            this.SuspendLayout();

            this.Name = "DesktopMirrorForm";
            this.Text = "Desktop Mirror - Left-click to interact, ESC to exit";
            this.TopMost = true;
            this.StartPosition = FormStartPosition.CenterScreen;
            this.BackColor = Color.Black;
            this.FormBorderStyle = FormBorderStyle.None;
            this.ShowIcon = true;
            this.Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);

            m_desktopPictureBox = new PictureBox();
            m_desktopPictureBox.Dock = DockStyle.Fill;
            m_desktopPictureBox.SizeMode = PictureBoxSizeMode.CenterImage;
            m_desktopPictureBox.MouseDown += OnDesktopMouseDown;
            m_desktopPictureBox.MouseMove += OnDesktopMouseMove;
            m_desktopPictureBox.MouseUp += OnDesktopMouseUp;
            m_desktopPictureBox.MouseDoubleClick += OnDesktopMouseDoubleClick;
            m_desktopPictureBox.Paint += DesktopPictureBox_Paint;
            m_desktopPictureBox.BackColor = Color.Black;
            this.Controls.Add(m_desktopPictureBox);

            this.ResumeLayout(false);
        }

        private float GetDpiScale()
        {
            Screen screen = Screen.FromControl(this);
            using (Graphics g = screen.DeviceName != null ? Graphics.FromHwnd(this.IsHandleCreated ? this.Handle : IntPtr.Zero) : this.CreateGraphics())
            {
                return g.DpiX / 96f; // 96 is the default DPI
            }
        }

        private void SetupForm()
        {
            var primaryScreen = m_allScreens[m_currentScreenIndex]; // Initially primary
            Rectangle primaryWorkingArea = primaryScreen.WorkingArea;
            m_desktopWidth = primaryWorkingArea.Width;
            m_desktopHeight = primaryWorkingArea.Height;
            InitializeWallpaperCaching();

            var currentScreen = Screen.FromHandle(this.Handle);
            Rectangle currentScreenBounds = currentScreen.Bounds;
            // Get DPI scaling factor
            float dpiScale = GetDpiScale();

            // Reference: 700px height at 1080p (1920x1080) with 100% scaling (96 DPI)
            int referenceHeight = 700;
            int referenceResolutionHeight = 1080;

            // Scale height based on current resolution and DPI relative to reference
            float resolutionScale = (float)primaryWorkingArea.Height / referenceResolutionHeight;
            int initialHeight = (int)(referenceHeight * resolutionScale * (dpiScale / 1.0f)); // 1.0f = 96 DPI / 96 DPI
            double aspectRatio = (double)primaryWorkingArea.Width / primaryWorkingArea.Height;
            int initialWidth = (int)(initialHeight * aspectRatio);

            this.ClientSize = new Size(initialWidth, initialHeight);

            int x = currentScreenBounds.Left + (currentScreenBounds.Width - initialWidth) / 2;
            int y = currentScreenBounds.Top + (currentScreenBounds.Height - initialHeight) / 2;
            this.Location = new Point(x, y);

            // Keep on top
            this.TopMost = true;
        }

        private void StartDesktopCapture()
        {
            m_refreshTimer = new Timer();
            // you can choose between a single snapshot (set Interval to 0 and call Capture once),
            // or periodic updates (e.g., 250ms). Here we keep periodic but capturing only desktop.
            m_refreshTimer.Interval = 900;
            m_refreshTimer.Tick += CaptureDesktop;
            m_refreshTimer.Start();

            // initial capture immediately
            CaptureDesktop(null, null);
        }

        /// <summary>
        /// Find the desktop top-level window and the SysListView32 that holds icons.
        /// This enumerates top-level windows and searches for a child named "SHELLDLL_DefView"
        /// then finds its child "SysListView32".
        /// </summary>
        private void FindDesktopHandles()
        {
            m_desktopListViewHwnd = IntPtr.Zero;
            m_desktopTopHwnd = IntPtr.Zero;

            // First try quick GetShellWindow -> try its child
            IntPtr shell = GetShellWindow();
            if (shell != IntPtr.Zero)
            {
                // Try to find SHELLDLL_DefView under it
                IntPtr defView = FindWindowEx(shell, IntPtr.Zero, "SHELLDLL_DefView", null);
                if (defView != IntPtr.Zero)
                {
                    IntPtr list = FindWindowEx(defView, IntPtr.Zero, "SysListView32", "FolderView");
                    if (list == IntPtr.Zero)
                        list = FindWindowEx(defView, IntPtr.Zero, "SysListView32", null);

                    if (list != IntPtr.Zero)
                    {
                        m_desktopListViewHwnd = list;
                        m_desktopTopHwnd = shell;
                        return;
                    }
                }
            }

            // Robust fallback: enumerate windows and find a window that has a SHELLDLL_DefView child
            EnumWindows((hWnd, lParam) =>
            {
                // We skip invisible windows quickly by checking class name lengths
                var className = new StringBuilder(256);
                GetClassName(hWnd, className, className.Capacity);
                string cls = className.ToString();
                // Look for any top-level that contains SHELLDLL_DefView
                IntPtr defView = FindWindowEx(hWnd, IntPtr.Zero, "SHELLDLL_DefView", null);
                if (defView != IntPtr.Zero)
                {
                    IntPtr list = FindWindowEx(defView, IntPtr.Zero, "SysListView32", "FolderView");
                    if (list == IntPtr.Zero) list = FindWindowEx(defView, IntPtr.Zero, "SysListView32", null);

                    if (list != IntPtr.Zero)
                    {
                        m_desktopListViewHwnd = list;
                        m_desktopTopHwnd = hWnd;
                        return false; // stop enumeration
                    }
                }
                return true; // continue
            }, IntPtr.Zero);
        }

        // Call this once in constructor (after InitializeComponent) to load and to start listening:
        private void InitializeWallpaperCaching()
        {
            LoadWallpaper(); // initial load
            SystemEvents.UserPreferenceChanged += SystemEvents_UserPreferenceChanged;
        }

        // Unsubscribe and dispose on close
        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            SystemEvents.UserPreferenceChanged -= SystemEvents_UserPreferenceChanged;
            m_cachedWallpaper?.Dispose();
            m_cachedWallpaper = null;

            // existing cleanup...
            m_refreshTimer?.Stop();
            m_refreshTimer?.Dispose();
            m_animationTimer?.Stop();
            m_animationTimer?.Dispose();
            m_desktopPictureBox?.Image?.Dispose();

            m_reusableIconsBmp?.Dispose();
            m_reusableIconsBmp = null;
            m_reusableComposedBmp?.Dispose();
            m_reusableComposedBmp = null;

            base.OnFormClosed(e);
        }

        // Event handler: reload when desktop preference changes (wallpaper change triggers Desktop category)
        private void SystemEvents_UserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
        {
            if (e.Category == UserPreferenceCategory.Desktop)
            {
                // SystemEvents may be raised on a non-UI thread — marshal to UI thread
                if (this.IsHandleCreated && !this.IsDisposed)
                    this.BeginInvoke((Action)(() => LoadWallpaper()));
                else
                    LoadWallpaper();
            }
        }

        // Get wallpaper file path using SPI_GETDESKWALLPAPER
        private string GetWallpaperPath()
        {
            StringBuilder sb = new StringBuilder(MAX_PATH);
            if (SystemParametersInfo(SPI_GETDESKWALLPAPER, sb.Capacity, sb, 0))
            {
                string path = sb.ToString();
                if (!string.IsNullOrWhiteSpace(path))
                    return path;
            }
            return null;
        }

        // Load wallpaper into cachedWallpaper (copy so file isn't locked), safely disposing old
        private void LoadWallpaper()
        {
            string path = GetWallpaperPath();
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                // no wallpaper file (slideshow, solid color, or missing). Dispose existing.
                var old = System.Threading.Interlocked.Exchange(ref m_cachedWallpaper, null);
                old?.Dispose();
                return;
            }

            try
            {
                // Load without locking file: read into memory stream, then create Bitmap copy
                using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var src = Image.FromStream(fs))
                {
                    // create a copy (Bitmap) that does NOT retain file locks
                    var bmpCopy = new Bitmap(src.Width, src.Height, PixelFormat.Format24bppRgb);
                    using (Graphics g = Graphics.FromImage(bmpCopy))
                    {
                        g.DrawImage(src, 0, 0, src.Width, src.Height);
                    }

                    // swap atomically and dispose old
                    var old = System.Threading.Interlocked.Exchange(ref m_cachedWallpaper, bmpCopy);
                    old?.Dispose();
                }
            }
            catch (Exception ex)
            {
                // if loading fails, clear cache and optionally log
                System.Diagnostics.Debug.WriteLine($"LoadWallpaper failed: {ex.Message}");
                var old = System.Threading.Interlocked.Exchange(ref m_cachedWallpaper, null);
                old?.Dispose();
            }
        }

        private void CaptureDesktop(object sender, EventArgs e)
        {
            try
            {
                // Ensure we have desktop handles
                if (m_desktopTopHwnd == IntPtr.Zero || m_desktopListViewHwnd == IntPtr.Zero)
                    FindDesktopHandles();

                // If not found, fallback to full screen copy (no icons-only capture possible)
                if (m_desktopTopHwnd == IntPtr.Zero)
                {
                    CaptureFullScreenToPictureBox();
                    return;
                }

                // Get desktop window rect (may be virtual-screen sized)
                if (!GetWindowRect(m_desktopTopHwnd, out RECT rect))
                {
                    CaptureFullScreenToPictureBox();
                    return;
                }

                int fullWidth = rect.Right - rect.Left;
                int fullHeight = rect.Bottom - rect.Top;
                if (fullWidth <= 0 || fullHeight <= 0)
                {
                    CaptureFullScreenToPictureBox();
                    return;
                }

                // Reuse or create icons bitmap
                if (m_reusableIconsBmp == null || m_reusableIconsBmp.Width != fullWidth || m_reusableIconsBmp.Height != fullHeight)
                {
                    m_reusableIconsBmp?.Dispose();
                    m_reusableIconsBmp = new Bitmap(fullWidth, fullHeight, PixelFormat.Format24bppRgb);
                }

                // Capture the desktop top-level window into the reusable bitmap (this gives icons but usually black background)
                using (Graphics g = Graphics.FromImage(m_reusableIconsBmp))
                {
                    IntPtr hdc = g.GetHdc();
                    bool ok = PrintWindow(m_desktopTopHwnd, hdc, 0);
                    g.ReleaseHdc(hdc);

                    if (!ok)
                    {
                        // fallback draw - should rarely happen
                        g.Clear(Color.Black); // Clear instead of drawing empty bitmap
                    }
                }

                // Decide which monitor area to show. By default show primary monitor.
                Rectangle targetMonitor = m_allScreens[m_currentScreenIndex].WorkingArea;

                // Compute crop offset inside the captured iconsBmp (captured origin corresponds to rect.Left/Top)
                Rectangle bmpBounds = new Rectangle(0, 0, m_reusableIconsBmp.Width, m_reusableIconsBmp.Height);
                Rectangle cropRect = new Rectangle(
                    targetMonitor.Left - rect.Left,
                    targetMonitor.Top - rect.Top,
                    targetMonitor.Width,
                    targetMonitor.Height);

                cropRect = Rectangle.Intersect(bmpBounds, cropRect);

                Bitmap iconsCropped = null;
                if (cropRect.Width > 0 && cropRect.Height > 0)
                {
                    if (cropRect.X == 0 && cropRect.Y == 0 && cropRect.Width == m_reusableIconsBmp.Width && cropRect.Height == m_reusableIconsBmp.Height)
                    {
                        iconsCropped = m_reusableIconsBmp;
                    }
                    else
                    {
                        iconsCropped = m_reusableIconsBmp.Clone(cropRect, m_reusableIconsBmp.PixelFormat);
                    }
                }
                else
                {
                    // couldn't crop properly -> fallback
                    iconsCropped = m_reusableIconsBmp;
                }

                // Target display size (the PictureBox client size)
                int targetW = Math.Max(1, m_desktopPictureBox.ClientSize.Width);
                int targetH = Math.Max(1, m_desktopPictureBox.ClientSize.Height);

                // Reuse or create composed bitmap
                if (m_reusableComposedBmp == null || m_reusableComposedBmp.Width != targetW || m_reusableComposedBmp.Height != targetH)
                {
                    m_reusableComposedBmp?.Dispose();
                    m_reusableComposedBmp = new Bitmap(targetW, targetH, PixelFormat.Format24bppRgb);
                }

                // Prepare final composed bitmap
                using (Graphics g = Graphics.FromImage(m_reusableComposedBmp))
                {
                    g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.Bilinear;
                    g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighSpeed;
                    g.CompositingQuality = System.Drawing.Drawing2D.CompositingQuality.HighSpeed;

                    if (m_cachedWallpaper != null)
                    {
                        Rectangle destRect = new Rectangle(0, 0, targetW, targetH);
                        Rectangle srcRect = new Rectangle(0, 0, m_cachedWallpaper.Width, m_cachedWallpaper.Height);
                        float targetAspect = (float)targetW / targetH;
                        float wallpaperAspect = (float)m_cachedWallpaper.Width / m_cachedWallpaper.Height;

                        if (wallpaperAspect > targetAspect)
                        {
                            // Wallpaper is wider: crop sides
                            int cropWidth = (int)(m_cachedWallpaper.Height * targetAspect);
                            int cropX = (m_cachedWallpaper.Width - cropWidth) / 2;
                            srcRect = new Rectangle(cropX, 0, cropWidth, m_cachedWallpaper.Height);
                        }
                        else
                        {
                            // Wallpaper is taller: crop top/bottom
                            int cropHeight = (int)(m_cachedWallpaper.Width / targetAspect);
                            int cropY = (m_cachedWallpaper.Height - cropHeight) / 2;
                            srcRect = new Rectangle(0, cropY, m_cachedWallpaper.Width, cropHeight);
                        }

                        // Draw cropped wallpaper
                        g.DrawImage(m_cachedWallpaper, destRect, srcRect, GraphicsUnit.Pixel);
                    }
                    else
                    {
                        g.Clear(Color.Black);
                    }

                    // 2) Draw the icons layer on top, using a color-key to treat pure black as transparent.
                    if (iconsCropped != null)
                    {
                        // Use ImageAttributes to treat black (0,0,0) as transparent so wallpaper shows through.
                        using (ImageAttributes ia = new ImageAttributes())
                        {
                            // treat exact black as transparent. NOTE: if icons contain true black pixels,
                            // they will also become transparent. If this is a problem, we can build a custom mask.
                            ia.SetColorKey(Color.FromArgb(0, 0, 0), Color.FromArgb(0, 0, 0));

                            // Draw iconsCropped scaled from its size to the PictureBox size
                            g.DrawImage(
                                        iconsCropped,
                                        new Rectangle(0, 0, targetW, targetH), // destination rectangle
                                        0, 0,                                  // source X,Y
                                        iconsCropped.Width,                     // source width
                                        iconsCropped.Height,                    // source height
                                        GraphicsUnit.Pixel,
                                        ia                                      // ImageAttributes
                                    );

                        }
                    }
                }

                // Assign the reusable composed bitmap directly to the PictureBox (no extra copy)
                Image oldImage = m_desktopPictureBox.Image;
                m_desktopPictureBox.Image = m_reusableComposedBmp;
                if (oldImage != null && oldImage != m_desktopPictureBox.Image)
                {
                    oldImage.Dispose();
                }

                // cleanup (dispose cloned cropped if it was cloned)
                if (iconsCropped != m_reusableIconsBmp)
                {
                    iconsCropped?.Dispose();
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Desktop capture error (compose): {ex.Message}");
                // fallback to a simpler capture so UI remains responsive
                CaptureFullScreenToPictureBox();
            }
        }

        // small helper fallback - use fullscreen copy
        private void CaptureFullScreenToPictureBox()
        {
            try
            {
                // Target display size
                int targetW = Math.Max(1, m_desktopPictureBox.ClientSize.Width);
                int targetH = Math.Max(1, m_desktopPictureBox.ClientSize.Height);

                Rectangle targetMonitor = m_allScreens[m_currentScreenIndex].WorkingArea;

                // Capture full screen and scale to target
                using (Bitmap screen = new Bitmap(targetMonitor.Width, targetMonitor.Height, PixelFormat.Format24bppRgb))
                {
                    using (Graphics g = Graphics.FromImage(screen))
                    {
                        g.CopyFromScreen(targetMonitor.Left, targetMonitor.Top, 0, 0, new Size(targetMonitor.Width, targetMonitor.Height), CopyPixelOperation.SourceCopy);
                    }

                    // Scale to target size
                    Bitmap scaled = new Bitmap(targetW, targetH, PixelFormat.Format24bppRgb);
                    using (Graphics g = Graphics.FromImage(scaled))
                    {
                        g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.Bilinear;
                        g.DrawImage(screen, 0, 0, targetW, targetH);
                    }

                    Image old = m_desktopPictureBox.Image;
                    m_desktopPictureBox.Image = scaled;
                    if (old != null && old != m_desktopPictureBox.Image)
                    {
                        old.Dispose();
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Fallback capture error: {ex.Message}");
            }
        }

        private void OnDesktopMouseDown(object sender, MouseEventArgs e)
        {
            // Handle left-click for desktop interaction
            if (e.Button == MouseButtons.Left)
            {
                Point desktopCoords = ConvertToDesktopCoordinates(e.Location);
                if (desktopCoords == Point.Empty) return;
                Rectangle currentScreenBounds = m_allScreens[m_currentScreenIndex].WorkingArea;
                int absoluteX = currentScreenBounds.Left + desktopCoords.X;
                int absoluteY = currentScreenBounds.Top + desktopCoords.Y;
                PerformDesktopDoubleClick(absoluteX, absoluteY);
                bool isIcon = IsIconClick(desktopCoords);
                if (isIcon)
                {
                    this.Close();
                }
                else
                {
                    Thread.Sleep(INTER_CLICK_DELAY_MS * 10);
                    if (this.Handle != GetForegroundWindow())
                        this.Close();
                }
            }
            // Handle right-click to start dragging the window
            else if (e.Button == MouseButtons.Right)
            {
                m_isDragging = true;
                m_dragStartPoint = new Point(e.X, e.Y); // Store the starting point
            }
        }

        // New method to check if the click was on an icon by examining the icons layer bitmap
        private bool IsIconClick(Point desktopCoords)
        {
            Bitmap iconsLayer = CaptureIconsLayer();
            if (iconsLayer == null)
                return false;

            try
            {
                int width = iconsLayer.Width;
                int height = iconsLayer.Height;
                bool hasNonBlack = false;

                for (int dx = -1; dx <= 1; dx++)
                {
                    for (int dy = -1; dy <= 1; dy++)
                    {
                        int px = desktopCoords.X + dx;
                        int py = desktopCoords.Y + dy;
                        if (px >= 0 && px < width && py >= 0 && py < height)
                        {
                            Color color = iconsLayer.GetPixel(px, py);
                            if (color != Color.FromArgb(255, 0, 0, 0))
                            {
                                hasNonBlack = true;
                                break;
                            }
                        }
                    }
                    if (hasNonBlack) break;
                }

                return hasNonBlack;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Icon check error: {ex.Message}");
                return false;
            }
            finally
            {
                iconsLayer.Dispose();
            }
        }

        // New method to capture the icons layer bitmap (similar to CaptureDesktop's icons capture)
        private Bitmap CaptureIconsLayer()
        {
            try
            {
                if (m_desktopTopHwnd == IntPtr.Zero || m_desktopListViewHwnd == IntPtr.Zero)
                    FindDesktopHandles();

                if (m_desktopTopHwnd == IntPtr.Zero)
                    return null;

                if (!GetWindowRect(m_desktopTopHwnd, out RECT rect))
                    return null;

                int fullWidth = rect.Right - rect.Left;
                int fullHeight = rect.Bottom - rect.Top;
                if (fullWidth <= 0 || fullHeight <= 0)
                    return null;

                Bitmap iconsBmp = new Bitmap(fullWidth, fullHeight, PixelFormat.Format24bppRgb);
                using (Graphics g = Graphics.FromImage(iconsBmp))
                {
                    IntPtr hdc = g.GetHdc();
                    bool ok = PrintWindow(m_desktopTopHwnd, hdc, 0);
                    g.ReleaseHdc(hdc);

                    if (!ok)
                    {
                        g.Clear(Color.Black);
                    }
                }

                Rectangle targetMonitor = m_allScreens[m_currentScreenIndex].WorkingArea;

                Rectangle bmpBounds = new Rectangle(0, 0, iconsBmp.Width, iconsBmp.Height);
                Rectangle cropRect = new Rectangle(
                    targetMonitor.Left - rect.Left,
                    targetMonitor.Top - rect.Top,
                    targetMonitor.Width,
                    targetMonitor.Height);

                cropRect = Rectangle.Intersect(bmpBounds, cropRect);

                if (cropRect.Width <= 0 || cropRect.Height <= 0)
                {
                    iconsBmp.Dispose();
                    return null;
                }

                Bitmap iconsCropped = iconsBmp.Clone(cropRect, iconsBmp.PixelFormat);
                iconsBmp.Dispose();

                return iconsCropped;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Icons layer capture error: {ex.Message}");
                return null;
            }
        }

        // This method moves the form when the mouse is dragged
        private void OnDesktopMouseMove(object sender, MouseEventArgs e)
        {
            if (m_isDragging)
            {
                // Get the current position of the mouse on the screen
                Point currentScreenPos = PointToScreen(e.Location);

                // Calculate the new location for the form
                // It's the current mouse position minus the offset from where the drag started
                this.Location = new Point(currentScreenPos.X - this.m_dragStartPoint.X,
                                          currentScreenPos.Y - this.m_dragStartPoint.Y);
            }
        }

        // This method stops the dragging when the mouse button is released
        private void OnDesktopMouseUp(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Right)
            {
                m_isDragging = false;
            }
        }

        private void OnDesktopMouseDoubleClick(object sender, MouseEventArgs e)
        {
            // If the right mouse button was double-clicked, close the form.
            if (e.Button == MouseButtons.Right)
            {
                this.Close();
            }
        }

        private void DesktopPictureBox_Paint(object sender, PaintEventArgs e)
        {
            using (Pen pen = new Pen(Color.DodgerBlue, 2))
            {
                Rectangle borderRect = new Rectangle(0, 0, m_desktopPictureBox.ClientSize.Width - 1, m_desktopPictureBox.ClientSize.Height - 1);
                e.Graphics.DrawRectangle(pen, borderRect);
            }

            /*if (m_animationTimer.Enabled)
            {
                float t = (float)m_animationPosition / (float)Math.Sqrt(m_desktopPictureBox.Width * m_desktopPictureBox.Width + m_desktopPictureBox.Height * m_desktopPictureBox.Height);
                int x = (int)(t * (m_desktopPictureBox.Width / m_desktopPictureBox.Height) * m_desktopPictureBox.Width);
                int y = m_desktopPictureBox.Height - (int)(t * m_desktopPictureBox.Height); // From bottom to top

                using (Brush brush = new LinearGradientBrush(
                    new Point(x - m_desktopPictureBox.Width, y + m_desktopPictureBox.Height / 2), // Start of gradient (bottom-left relative to position)
                    new Point(x + m_desktopPictureBox.Width, y - m_desktopPictureBox.Height / 2), // End of gradient (top-right relative to position)
                    Color.FromArgb(0, 255, 255, 255), // Transparent white start
                    Color.FromArgb(30, 255, 255, 255))) // Semi-opaque white peak
                {
                    e.Graphics.FillRectangle(brush, x - m_desktopPictureBox.Width / 2, y - m_desktopPictureBox.Height / 2, m_desktopPictureBox.Width * 2, m_desktopPictureBox.Height * 2);
                }
            }*/

            if (m_animationTimer.Enabled)
            {
                float t = (float)m_animationPosition / (float)Math.Sqrt(m_desktopPictureBox.Width * m_desktopPictureBox.Width + m_desktopPictureBox.Height * m_desktopPictureBox.Height);
                int x = (int)(t * (m_desktopPictureBox.Width / m_desktopPictureBox.Height) * m_desktopPictureBox.Width);
                int y = m_desktopPictureBox.Height - (int)(t * m_desktopPictureBox.Height); // From bottom to top

                // Band size proportional to form's diagonal (1/3 for a focused effect)
                int bandSize = (int)(Math.Sqrt(m_desktopPictureBox.Width * m_desktopPictureBox.Width + m_desktopPictureBox.Height * m_desktopPictureBox.Height));
                int halfBandSize = bandSize / 2;

                // Define gradient along the diagonal path
                using (Brush brush = new LinearGradientBrush(
                    new Point(x - halfBandSize, y + halfBandSize), // Start at bottom-left of band
                    new Point(x + halfBandSize, y - halfBandSize), // End at top-right of band
                    Color.FromArgb(0, 255, 255, 255), // Fully transparent start
                    Color.FromArgb(50, 255, 255, 255))) // Peak opacity
                {
                    // Add color stops for smoother transition
                    LinearGradientBrush linearBrush = (LinearGradientBrush)brush;
                    linearBrush.SetSigmaBellShape(0.9f, 0.7f);
                    //linearBrush.SetBlendTriangularShape(0.5f, 1.0f); // Peak at middle, fade both sides
                    e.Graphics.FillRectangle(brush, x - halfBandSize, y - halfBandSize, bandSize*2, bandSize*2);
                }
            }
        }

        /// <summary>
        /// Convert PictureBox coordinate to desktop (screen) coordinate.
        /// Then returns point relative to primary screen top-left (screen coordinates).
        /// </summary>
        private Point ConvertToDesktopCoordinates(Point controlPoint)
        {
            if (m_desktopPictureBox.Image == null) return Point.Empty;

            Rectangle imageBounds = GetImageBoundsInPictureBox();
            if (!imageBounds.Contains(controlPoint)) return Point.Empty;

            double relativeX = (double)(controlPoint.X - imageBounds.X) / imageBounds.Width;
            double relativeY = (double)(controlPoint.Y - imageBounds.Y) / imageBounds.Height;

            int desktopX = (int)(relativeX * m_desktopWidth);
            int desktopY = (int)(relativeY * m_desktopHeight);

            desktopX = Math.Max(0, Math.Min(m_desktopWidth - 1, desktopX));
            desktopY = Math.Max(0, Math.Min(m_desktopHeight - 1, desktopY));

            return new Point(desktopX, desktopY);
        }

        private Rectangle GetImageBoundsInPictureBox()
        {
            if (m_desktopPictureBox.Image == null) return Rectangle.Empty;

            int pbWidth = m_desktopPictureBox.Width;
            int pbHeight = m_desktopPictureBox.Height;
            int imgWidth = m_desktopPictureBox.Image.Width;
            int imgHeight = m_desktopPictureBox.Image.Height;

            double pbAspect = (double)pbWidth / pbHeight;
            double imgAspect = (double)imgWidth / imgHeight;

            int displayWidth, displayHeight, x, y;
            if (pbAspect > imgAspect)
            {
                displayHeight = pbHeight;
                displayWidth = (int)(pbHeight * imgAspect);
                x = (pbWidth - displayWidth) / 2;
                y = 0;
            }
            else
            {
                displayWidth = pbWidth;
                displayHeight = (int)(pbWidth / imgAspect);
                x = 0;
                y = (pbHeight - displayHeight) / 2;
            }

            return new Rectangle(x, y, displayWidth, displayHeight);
        }

        /// <summary>
        /// Perform a double click on the desktop icons by posting messages directly to the SysListView32 window.
        /// This bypasses top-most windows because we post the message to the desktop listview.
        /// </summary>
        private void PerformDesktopDoubleClick(int screenX, int screenY)
        {
            try
            {
                if (m_desktopListViewHwnd == IntPtr.Zero)
                {
                    FindDesktopHandles();
                    if (m_desktopListViewHwnd == IntPtr.Zero)
                    {
                        System.Diagnostics.Debug.WriteLine("Desktop listview handle not found; cannot post click.");
                        return;
                    }
                }

                // Convert screen coordinates to client coordinates of the listview
                POINT pt = new POINT(screenX, screenY);
                // ScreenToClient expects screen coords relative to the target window, but our API requires
                // translating using MapWindowPoints when dealing with different windows. We'll call ScreenToClient on the listview.
                bool ok = ScreenToClient(m_desktopListViewHwnd, ref pt);
                if (!ok)
                {
                    // as a fallback, convert using desktop top window rect offset
                    if (m_desktopTopHwnd != IntPtr.Zero && GetWindowRect(m_desktopTopHwnd, out RECT r))
                    {
                        pt.X = screenX - r.Left;
                        pt.Y = screenY - r.Top;
                    }
                }

                // lParam format: (y << 16) | (x & 0xFFFF)
                IntPtr lParamDown = (IntPtr)((pt.Y << 16) | (pt.X & 0xFFFF));
                UIntPtr wParam = (UIntPtr)MK_LBUTTON;

                // Send sequence: down, up, dblclk, up (some combos might also accept dblclk only, but this is robust)
                PostMessage(m_desktopListViewHwnd, WM_LBUTTONDOWN, wParam, lParamDown);
                PostMessage(m_desktopListViewHwnd, WM_LBUTTONUP, wParam, lParamDown);

                // short delay between clicks is helpful on some systems
                System.Threading.Thread.Sleep(INTER_CLICK_DELAY_MS);

                PostMessage(m_desktopListViewHwnd, WM_LBUTTONDBLCLK, wParam, lParamDown);
                PostMessage(m_desktopListViewHwnd, WM_LBUTTONUP, wParam, lParamDown);

                System.Diagnostics.Debug.WriteLine($"Posted double-click to desktop listview at client coords {pt.X},{pt.Y} (screen {screenX},{screenY}).");
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Double-click post error: {ex.Message}");
            }
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            switch (keyData)
            {
                case Keys.Escape:
                    this.Close();
                    return true;
                case Keys.Tab:
                    m_currentScreenIndex = (m_currentScreenIndex + 1) % m_allScreens.Length;
                    UpdateDesktopDimensions();
                    CaptureDesktop(null, null);
                    TriggerAnimation();
                    return true;
                case Keys.H:
                    MessageBox.Show("Help:\n- Left-click: Interact with desktop (it opens files and programs from the desktop)\n- Right-click drag: Move the window\n- Right-double-click: Close the app\n- ESC: Close the app\n- Tab: Cycles between desktops", "Desktop Mirror Help", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return true;
                default:
                    return base.ProcessCmdKey(ref msg, keyData);
            }
        }

        private void UpdateDesktopDimensions()
        {
            // Save current center position
            int centerX = this.Location.X + this.Width / 2;
            int centerY = this.Location.Y + this.Height / 2;

            var currentScreen = m_allScreens[m_currentScreenIndex];
            m_desktopWidth = currentScreen.WorkingArea.Width;
            m_desktopHeight = currentScreen.WorkingArea.Height;

            // Optionally resize form to match new aspect ratio, keeping height constant
            double aspectRatio = (double)m_desktopWidth / m_desktopHeight;
            int newHeight = this.ClientSize.Height;
            int newWidth = (int)(newHeight * aspectRatio);
            this.ClientSize = new Size(newWidth, newHeight);

            // Adjust location to keep center fixed
            int newX = centerX - newWidth / 2;
            int newY = centerY - newHeight / 2;
            this.Location = new Point(newX, newY);
        }

        private void TriggerAnimation()
        {
            m_animationPosition = -m_desktopPictureBox.Width; // Start off-screen left
            m_animationTimer.Start();
        }

        private void OnAnimationTimerTick(object sender, EventArgs e)
        {
            m_animationPosition += (int)m_desktopPictureBox.Width / 10;
            int maxDistance = (int)Math.Sqrt(m_desktopPictureBox.Width * m_desktopPictureBox.Width + m_desktopPictureBox.Height * m_desktopPictureBox.Height) * 2;
            if (m_animationPosition > maxDistance)
            {
                m_animationTimer.Stop();
                CaptureDesktop(null, null); // Restore normal view
            }
            else
            {
                m_desktopPictureBox.Invalidate(); // Redraw with updated position
            }
        }
    }

    public class Program
    {
        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetProcessDpiAwarenessContext(IntPtr value);

        private static readonly IntPtr DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = new IntPtr(-4);

        [STAThread]
        public static void Main()
        {
            SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            try
            {
                using (var form = new DesktopMirrorForm())
                {
                    Application.Run(form);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Error starting Desktop Mirror: {ex.Message}", "Error",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
    }
}