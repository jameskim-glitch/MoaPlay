using System.Windows;
using System.Windows.Controls;
using static MoaPlay.Ui;

namespace MoaPlay;

// Used by the setup sheet and live queue. Setting the view to match an
// existing queue is not a new opt-in.
internal sealed class BatchPowerOptions : Border
{
    internal readonly CheckBox EnabledChoice = Check("작업이 끝나면 PC 자동 종료", false);
    internal readonly CheckBox AllowFailures = Check("일부 실패해도 종료", false);
    readonly TextBlock help = Txt("", 12.5, Soft, false, true);
    internal event Action<BatchPowerOff>? Edited;
    internal bool Touched { get; private set; }
    internal BatchPowerOff Choice => EnabledChoice.IsChecked != true ? BatchPowerOff.Off :
        AllowFailures.IsChecked == true ? BatchPowerOff.AllowPartialFailure : BatchPowerOff.OnSuccess;

    internal BatchPowerOptions(BatchPowerOff initial = BatchPowerOff.Off)
    {
        CornerRadius = new(9);
        Padding = new(13, 11, 13, 11);
        BorderThickness = new(1);
        var layout = GridOf("* a", "a a");
        Child = layout;
        layout.Put(EnabledChoice);
        layout.Put(AllowFailures, 1);
        layout.Put(help.Space(0, 6), 0, 1, 2);
        help.LineHeight = 19;
        EnabledChoice.Hint("이번 작업 목록에만 적용합니다. 영상 재생 중이거나 저장하지 않은 자막이 있으면 종료하지 않습니다.\n다른 앱에서 작업 중인 문서는 미리 저장하세요.");
        AllowFailures.Hint("저장한 결과가 한 편 이상 있으면 다른 영상의 오류가 있어도 종료합니다. 직접 중지하면 예약을 취소합니다.");
        EnabledChoice.Click += (_, _) => Change();
        AllowFailures.Click += (_, _) => Change();
        Sync(initial);
    }

    void Change()
    {
        Touched = true;
        Sync(Choice);
        Edited?.Invoke(Choice);
    }

    internal void Sync(BatchPowerOff choice)
    {
        bool on = choice != BatchPowerOff.Off;
        EnabledChoice.IsChecked = on;
        AllowFailures.ShowIf(on);
        AllowFailures.IsChecked = choice == BatchPowerOff.AllowPartialFailure;
        Background = Paint(on ? "#2C271E" : "#131A21");
        BorderBrush = Paint(on ? "#695538" : Line);
        help.Text = on
            ? "이번 목록만 적용  ·  작업 중 자동 절전 방지  ·  종료 전 60초 동안 취소 가능\n" +
              (choice == BatchPowerOff.AllowPartialFailure ? "한 편 이상 저장해야 종료합니다. " : "실패하면 종료하지 않습니다. ") +
              "직접 중지하거나 영상을 재생 중이면 취소됩니다."
            : "이번 목록에만 적용합니다. 종료 전 60초 동안 취소할 수 있습니다.";
    }
}
