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

foreach ($c in @($editor, $save, $cancel, $publish, $wrap, $status)) { $panel.Controls.Add($c) }
$form.Controls.Add($panel)
[System.Windows.Forms.Application]::Run($form)
