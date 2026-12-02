using System.Drawing;
using System.Windows.Forms;
using Twinput.App.Core;
using Twinput.Contracts;
using Xunit;

namespace Twinput.App.Tests;

/// <summary>
/// v0.5.0: 엔진이 연결 뒤 도우미 앱 상태를 Unknown → NeedsUpdate 로 바꿨는데 트레이 메뉴에 "업데이트" 항목이 나오지 않았다.
/// 실제 TrayMenu 객체로 상태가 시작 뒤에 바뀌는 경우를 재현한다.
/// </summary>
[Collection("UiLanguage")]
public class CompanionMenuLiveTests
{
}
