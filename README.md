# Read Bluetooth LE glucose meter data


## Console app written in C#

Application written in C# using .NET 10 and Universal Windows Platform

Reads measurements using Bluetooth Glucose Service
https://www.bluetooth.com/specifications/specs/gls-1-0-1/

Tested with Ascensia Contour Next and Roche Accu-Chek Guide Me on Windows 11

Supports multiple, active concurrent devices.

Can be backported to earlier .NET versions and Windows 10

Developed using JetBrains Rider 2025.3.1 - 2026.3.0.2

Tested with Visual Studio 2022 and Visual Studio 2026

Writes measurements to file [device name]\_[YYYYMMDD]\_[HHMMSS].csv'

Command line options:

--scanDuration=[seconds]&emsp;:&emsp;Duration in seconds to scan for device(s). Default is 10 seconds.  
--name=[device name]&emsp;:&emsp;Specify a known device, stops scanning when found or when timed out.  
--readDuration=[seconds]&emsp;:&emsp;Duration in seconds to read measurements from device. Default is 30 seconds.  
--unit=[mmol | mg]&emsp;:&emsp;Output measurement unit. Supports mmol/L or mg/dL. Default is mmol/L.  

