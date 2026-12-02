# A small WinForms app for testing the Windows UI Automation backend.
# Mirrors fixtures/apps/gtk3_test_app.py. Run: powershell -ExecutionPolicy Bypass -File winforms_test_app.ps1
Add-Type -AssemblyName System.Windows.Forms

$form = New-Object System.Windows.Forms.Form
$form.Text = "Pantomima Test App"
$form.Width = 400
$form.Height = 320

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

foreach ($c in @($editor, $save, $cancel, $publish, $wrap, $tile, $covered, $status)) { $panel.Controls.Add($c) }
$form.Controls.Add($panel)
[System.Windows.Forms.Application]::Run($form)
