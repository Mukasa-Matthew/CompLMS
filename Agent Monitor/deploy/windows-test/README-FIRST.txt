LabMonitor Agent V0.1 - First Windows test (collectors only)

1. Copy this entire folder to the Windows PC.
2. Double-click  Start-LabMonitor-Test  (the file ending in .cmd).
3. When Windows asks "Do you want to allow this app to make changes?", click Yes.
   An administrator account is required; without it the test will not run.
   If a blue "Windows protected your PC" box appears, click "More info" then "Run anyway".
4. Wait until the window says DONE. A folder opens with the result file selected:
   C:\Temp\labmonitor-inventory.json
5. Send that JSON file back for review.

Do not double-click LabMonitor.Agent.exe directly - that starts the agent in its
normal running mode instead of the one-time test.

This test installs nothing and sends nothing over the network.
