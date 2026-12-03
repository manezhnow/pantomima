# A small WinForms app for testing the Windows UI Automation backend.
# Mirrors fixtures/apps/gtk3_test_app.py. Run: powershell -ExecutionPolicy Bypass -File winforms_test_app.ps1
Add-Type -AssemblyName System.Windows.Forms

$form = New-Object System.Windows.Forms.Form
$form.Text = "Pantomima Test App"
# Wide enough for the TopDown panel to wrap its controls into a second column.
$form.Width = 800
$form.Height = 640

$panel = New-Object System.Windows.Forms.FlowLayoutPanel
$panel.Dock = "Fill"
$panel.FlowDirection = "TopDown"

$editor = New-Object System.Windows.Forms.TextBox
$editor.Name = "editor"
$editor.AccessibleName = "Text editor"
$editor.Width = 300

$status = New-Object System.Windows.Forms.Label
$status.Name = "status"
$status.Text = "Ready"
$status.AutoSize = $true

$save = New-Object System.Windows.Forms.Button
$save.Name = "save"
$save.Text = "Save"
$save.Add_Click({ $status.Text = "Saved: " + $editor.Text })

$cancel = New-Object System.Windows.Forms.Button
$cancel.Text = "Cancel"
$cancel.Enabled = $false

$publish = New-Object System.Windows.Forms.Button
$publish.Text = "Publish"
$publish.Enabled = $false
$timer = New-Object System.Windows.Forms.Timer
$timer.Interval = 800
$timer.Add_Tick({ $publish.Enabled = $true; $timer.Stop() })
$timer.Start()

$wrap = New-Object System.Windows.Forms.CheckBox
$wrap.Text = "Word wrap"

# A control with only a click handler and no UIA pattern, like many custom controls:
# clicking it needs pointer input.
$tile = New-Object System.Windows.Forms.Panel
$tile.AccessibleName = "Color tile"
$tile.BackColor = [System.Drawing.Color]::SteelBlue
$tile.Width = 120
$tile.Height = 30
$tile.Add_Click({ $status.Text = "Tile clicked" })

# The same, but covered by a button: a pointer click would hit the button instead.
$covered = New-Object System.Windows.Forms.Panel
$covered.Width = 120
$covered.Height = 30
$hiddenTile = New-Object System.Windows.Forms.Panel
$hiddenTile.AccessibleName = "Hidden tile"
$hiddenTile.Dock = "Fill"
$hiddenTile.Add_Click({ $status.Text = "Hidden tile clicked" })
$cover = New-Object System.Windows.Forms.Button
$cover.Text = "Cover"
$cover.Dock = "Fill"
$covered.Controls.Add($hiddenTile)
$covered.Controls.Add($cover)
$cover.BringToFront()

# Reports pointer gestures on its own label, so a pointer left over the pad by an
# earlier test cannot change the status: hover, right and double click, and the wheel.
$gestures = New-Object System.Windows.Forms.Label
$gestures.Text = "Not hovered"
$gestures.AutoSize = $true

function New-Tile([string]$name) {
    $t = New-Object System.Windows.Forms.Panel
    $t.AccessibleName = $name
    $t.BackColor = [System.Drawing.Color]::LightSteelBlue
    $t.Width = 120
    $t.Height = 30
    return $t
}

$pad = New-Tile "Pointer pad"
$pad.Add_MouseEnter({ $gestures.Text = "Hovered" })
$pad.Add_MouseLeave({ $gestures.Text = "Not hovered" })
$pad.Add_MouseClick({ param($s, $e) if ($e.Button -eq "Right") { $gestures.Text = "Right clicked" } })
$pad.Add_MouseDoubleClick({ param($s, $e) if ($e.Button -eq "Left") { $gestures.Text = "Double clicked" } })

# Wheel messages go to the focused window or to the one under the pointer, depending on
# a system setting, and then bubble up to parents. A message filter sees each one once.
Add-Type -ReferencedAssemblies System.Windows.Forms, System.Drawing -TypeDefinition @"
using System.Windows.Forms;
public class WheelCounter : IMessageFilter {
    public Control Target;
    public int Lines;
    public System.Action Changed;
    public bool PreFilterMessage(ref Message m) {
        if (m.Msg != 0x020A) return false; // WM_MOUSEWHEEL
        long l = m.LParam.ToInt64();
        var point = new System.Drawing.Point((short)(l & 0xFFFF), (short)((l >> 16) & 0xFFFF));
        if (!Target.RectangleToScreen(Target.ClientRectangle).Contains(point)) return false;
        Lines -= (short)((m.WParam.ToInt64() >> 16) & 0xFFFF) / 120; // positive delta is up
        Changed();
        return false;
    }
}
"@
$wheel = New-Object WheelCounter
$wheel.Target = $pad
$wheel.Changed = [System.Action]{ $gestures.Text = "Scrolled " + $wheel.Lines }
[System.Windows.Forms.Application]::AddMessageFilter($wheel)

# Drag the source onto the target: the source captures the mouse while the button is
# down, so it sees the release and checks where it happened.
$dragSource = New-Tile "Drag source"
$dropTarget = New-Tile "Drop target"
$dragSource.Add_MouseUp({
    $rect = $dropTarget.RectangleToScreen($dropTarget.ClientRectangle)
    if ($rect.Contains([System.Windows.Forms.Cursor]::Position)) { $gestures.Text = "Dropped on target" }
})
$dragRow = New-Object System.Windows.Forms.FlowLayoutPanel
$dragRow.AutoSize = $true
$dragSource.Margin = New-Object System.Windows.Forms.Padding(0, 0, 40, 0)
$dragRow.Controls.Add($dragSource)
$dragRow.Controls.Add($dropTarget)


# Richer widgets, after the status label: a menu, a list, a combobox, tabs and a slider.
# Each reports what happened in the status label.
$menu = New-Object System.Windows.Forms.MenuStrip
$edit = New-Object System.Windows.Forms.ToolStripMenuItem("Edit")
foreach ($label in @("Copy", "Paste")) {
    $item = New-Object System.Windows.Forms.ToolStripMenuItem($label)
    $item.Add_Click({ param($sender, $e) $status.Text = "Menu: " + $sender.Text })
    [void]$edit.DropDownItems.Add($item)
}
[void]$menu.Items.Add($edit)

$fruits = New-Object System.Windows.Forms.ListBox
$fruits.Name = "fruits"
$fruits.AccessibleName = "Fruits"
$fruits.Height = 60
foreach ($label in @("Apple", "Banana", "Cherry")) { [void]$fruits.Items.Add($label) }
$fruits.Add_SelectedIndexChanged({ $status.Text = "Fruit: " + $fruits.SelectedItem })

$size = New-Object System.Windows.Forms.ComboBox
$size.Name = "size"
$size.AccessibleName = "Size"
$size.DropDownStyle = "DropDownList"
foreach ($label in @("Small", "Medium", "Large")) { [void]$size.Items.Add($label) }
$size.SelectedIndex = 0
$size.Add_SelectedIndexChanged({ $status.Text = "Size: " + $size.SelectedItem })

$tabs = New-Object System.Windows.Forms.TabControl
$tabs.Name = "sections"
$tabs.AccessibleName = "Sections"
$tabs.Width = 300
$tabs.Height = 80
foreach ($title in @("General", "Advanced")) {
    $page = New-Object System.Windows.Forms.TabPage($title)
    $text = New-Object System.Windows.Forms.Label
    $text.Text = $title + " settings"
    $text.AutoSize = $true
    $page.Controls.Add($text)
    $tabs.TabPages.Add($page)
}
$tabs.Add_SelectedIndexChanged({ $status.Text = "Tab: " + $tabs.SelectedTab.Text })

$volume = New-Object System.Windows.Forms.TrackBar
$volume.Name = "volume"
$volume.AccessibleName = "Volume"
$volume.Minimum = 0
$volume.Maximum = 100
$volume.TickFrequency = 10
$volume.Value = 20
$volume.Width = 300
$volume.Add_ValueChanged({ $status.Text = "Volume: " + $volume.Value })

foreach ($c in @(
    $editor, $save, $cancel, $publish, $wrap, $tile, $covered, $pad, $dragRow, $gestures, $status,
    $fruits, $size, $tabs, $volume
)) {
    $panel.Controls.Add($c)
}
$form.Controls.Add($panel)
# Added after the panel so it docks first, above it.
$form.Controls.Add($menu)
$form.MainMenuStrip = $menu
[System.Windows.Forms.Application]::Run($form)
