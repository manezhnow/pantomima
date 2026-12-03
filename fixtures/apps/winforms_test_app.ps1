# A small WinForms app for testing the Windows UI Automation backend.
# Mirrors fixtures/apps/gtk3_test_app.py. Run: powershell -ExecutionPolicy Bypass -File winforms_test_app.ps1
Add-Type -AssemblyName System.Windows.Forms

$form = New-Object System.Windows.Forms.Form
$form.Text = "Pantomima Test App"
$form.Width = 480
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

foreach ($c in @($editor, $save, $cancel, $publish, $wrap, $tile, $covered, $status, $fruits, $size, $tabs, $volume)) {
    $panel.Controls.Add($c)
}
$form.Controls.Add($panel)
# Added after the panel so it docks first, above it.
$form.Controls.Add($menu)
$form.MainMenuStrip = $menu
[System.Windows.Forms.Application]::Run($form)
