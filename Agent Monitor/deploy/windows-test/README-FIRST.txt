LabMonitor Agent V0.1 - Windows test package

Copy this entire folder to the Windows PC, then double-click the steps in order.
Each step asks "Do you want to allow this app to make changes?" - click Yes.
An administrator account is required; without it nothing runs.

  1-Collector-Test     Collects inventory once.
                       Result: C:\Temp\labmonitor-inventory.json
  2-Install-Service    Installs the agent as a Windows service that reports to the
                       test server. Shows a report at the end.
  3-Check-Service      Writes a health report and opens it in Notepad.
                       Result: C:\Temp\labmonitor-service-check.txt
  4-Uninstall-Service  Removes the service, its data and the test certificate.

Send back the file each step produces, or a screenshot if a step fails.

If a blue "Windows protected your PC" box appears: click "More info", then "Run anyway".
Do not open the "files" folder or run LabMonitor.Agent.exe directly.

Before step 2 the PC needs network access to the test server.
In VMware: VM > Settings > Network Adapter > tick "Connected" and choose "NAT".
