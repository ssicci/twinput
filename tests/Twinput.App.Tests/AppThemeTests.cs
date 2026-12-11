using System.Drawing;
using System.Windows.Forms;
using Microsoft.Win32;
using Twinput.App.Core;
using Twinput.App.Native;
using Xunit;

namespace Twinput.App.Tests;

/// <summary>앱 테마: Windows 설정 값 해석, 업데이트 창과 트레이 메뉴의 라이트·다크.</summary>
[Collection("UiLanguage")]
public sealed class AppThemeTests
{
    [Theory]
    [InlineData(0, true)]
    [InlineData(1, false)]
    public void AppsUseLightThemeZeroMeansDark(int value, bool dark) => Assert.Equal(dark, AppTheme.IsDark(value));

    [Fact]
    public void MissingOrOddRegistryValueMeansLight()
    {
        Assert.False(AppTheme.IsDark(null));
        Assert.False(AppTheme.IsDark("0"));   // 문자열 값은 Windows 가 쓰는 형식이 아니다
    }

    [Theory]
    [InlineData(UserPreferenceCategory.General, true)]
    [InlineData(UserPreferenceCategory.Color, true)]
    [InlineData(UserPreferenceCategory.VisualStyle, true)]
    [InlineData(UserPreferenceCategory.Mouse, false)]
    [InlineData(UserPreferenceCategory.Keyboard, false)]
    public void OnlyThemeRelatedNotificationsReapplyTheTheme(UserPreferenceCategory category, bool reapply)
        => Assert.Equal(reapply, AppTheme.MayChangeTheme(category));

    private static void Sta(Action body)
    {
        Exception? error = null;
        var t = new Thread(() => { try { body(); } catch (Exception ex) { error = ex; } });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        Assert.Null(error);
    }

    private static IEnumerable<Control> All(Control root)
    {
        foreach (Control c in root.Controls)
        {
            yield return c;
            foreach (var d in All(c)) yield return d;
        }
    }

    [Fact]
    public void UpdateWindowUsesTheDarkPaletteEverywhereAndSwitchesBack()
    {
        Sta(() =>
        {
            using var form = new UpdateForm("0.2.0", "0.1.0", "notes", (_, _) => Task.CompletedTask)
                { StartPosition = FormStartPosition.Manual, Location = new Point(-20000, -20000) };
            form.Show();
            form.ApplyTheme(true);
            Application.DoEvents();
            var dark = WinFormsPalette.Dark;
            Assert.Equal(dark.Back, form.BackColor);
            foreach (var c in All(form).Where(c => c is not ProgressBar))
            {
                // 어두운 배경 위에 어두운 글자가 남은 컨트롤이 없어야 한다
                Assert.True(c.ForeColor.GetBrightness() > 0.6f, $"{c.GetType().Name} '{c.Text}' 글자색 {c.ForeColor}");
                Assert.True(c.BackColor.GetBrightness() < 0.3f, $"{c.GetType().Name} '{c.Text}' 배경색 {c.BackColor}");
            }
            Assert.Equal(1, SettingsWindowTests.ImmersiveDarkMode(form.Handle));   // 제목 표시줄도 어둡다

            form.ApplyTheme(false);
            Assert.Equal(WinFormsPalette.Light.Back, form.BackColor);
            Assert.All(All(form).OfType<Button>(), b => Assert.True(b.UseVisualStyleBackColor));   // 밝게는 시스템 버튼 모양 그대로
            Assert.Equal(0, SettingsWindowTests.ImmersiveDarkMode(form.Handle));
            form.Close();
        });
    }

    [Fact]
    public void TrayMenuUsesTheChosenPalette()
    {
        Sta(() =>
        {
            using var strip = new ContextMenuStrip();
            var sub = new ToolStripMenuItem("More");
            sub.DropDownItems.Add("Inner");
            strip.Items.AddRange(new ToolStripItem[] { new ToolStripMenuItem("Open"), new ToolStripSeparator(), sub });

            WinFormsTheme.Apply(strip, true);
            var r = Assert.IsType<WinFormsTheme.MenuRenderer>(strip.Renderer);
            Assert.Equal(WinFormsPalette.Dark, r.Palette);
            Assert.Equal(WinFormsPalette.Dark.MenuBack, strip.BackColor);
            Assert.All(strip.Items.Cast<ToolStripItem>(), i => Assert.Equal(WinFormsPalette.Dark.Fore, i.ForeColor));
            Assert.Equal(WinFormsPalette.Dark.Fore, sub.DropDownItems[0].ForeColor);   // 하위 메뉴도

            WinFormsTheme.Apply(strip, false);
            Assert.Equal(WinFormsPalette.Light, Assert.IsType<WinFormsTheme.MenuRenderer>(strip.Renderer).Palette);
            Assert.Equal(WinFormsPalette.Light.Fore, strip.Items[0].ForeColor);
        });
    }
}
