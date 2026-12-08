using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Advertisement;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Devices.Enumeration;
using Windows.Security.Cryptography;
using Windows.Storage.Streams;
using UnicodeEncoding = Windows.Storage.Streams.UnicodeEncoding;

namespace read_bt_glucose_meter_cs_app.bt_glucose_meter_cs;

// TODO: consider making output filename a command-line argument 

public static class ReadGlucoseMeterData
{
    private static int _scanInterval = 30;
    private static string _providedDeviceLocalName = "";

    private const string glucoseServiceUuid = "00001808-0000-1000-8000-00805f9b34fb";
    const string recordAccessControlPointCharacteristicUuid = "00002a52-0000-1000-8000-00805f9b34fb";
    const string glucoseMeasurementCharacteristicUuid = "00002a18-0000-1000-8000-00805f9b34fb";
    const string glucoseMeasurementContextCharacteristicUuid = "00002a34-0000-1000-8000-00805f9b34fb";


    

    private static readonly Guid GlucoseServiceUuid = BluetoothUuidHelper.FromShortId(0x1808);
    private static readonly Guid CtsCharacteristicUuid = BluetoothUuidHelper.FromShortId(0x2a2b);

    // Data structure to hold all read measurements from device
    private static readonly Dictionary<int, (DateTime?, float?, bool, string?)>
        Measurements = []; // seqno, (timestamp, measurement, hasMealCtx, mealCtx)


    public static async Task Main(string[] args)
    {
        ulong selectedDeviceBluetoothAddress = 0;

        foreach (var arg in args)
        {
            // Console.WriteLine(arg);

            if (arg.StartsWith("--scanInterval="))
            {
                _scanInterval = int.Parse(arg["--scanInterval=".Length..]);
                //Console.WriteLine($"Arg: Scan Interval: { _scanInterval}");
            }
            else if (arg.StartsWith("--name="))
            {
                _providedDeviceLocalName = arg["--name=".Length..];
                //Console.WriteLine($"Arg: Device Local Name: {_deviceLocalName}");
            }
        }

        var tcs = new TaskCompletionSource<bool>();


        // create ble advertisement watcher
        var advertisementWatcher = new BluetoothLEAdvertisementWatcher()
        {
            ScanningMode = BluetoothLEScanningMode.Active
        };


        var foundNamedDevice = false;
        var devices = new Dictionary<ulong, string>();


        advertisementWatcher.Received += (_, advert) =>
        {
            var isScannable = advert.IsScannable;
            var isConnectable = advert.IsConnectable;

            if (advert.Advertisement.ServiceUuids.Contains(GlucoseServiceUuid))
            {
                if (devices.ContainsKey(advert.BluetoothAddress))
                {
                    // Console.WriteLine("Found existing Glucose Service device");
                    return;
                }

                if (advert.AdvertisementType == BluetoothLEAdvertisementType.ConnectableUndirected)
                {
                    Console.WriteLine("Found Glucose Service device");

                    Console.WriteLine("Adv device address: " + advert.BluetoothAddress);
                    Console.WriteLine("Adv local name: " + advert.Advertisement.LocalName);
                    Console.WriteLine("Adv type:" + advert.AdvertisementType);
                    Console.WriteLine($"IsScannable: {isScannable}");
                    Console.WriteLine($"IsConnectable: {isConnectable}");

                    if (!isScannable || !isConnectable)
                    {
                        Console.WriteLine("Found non-scannable or non-connectable Glucose Service device");
                        return;
                    }
                    
                    // Expecting scan response to set local name
                    // however, valid local name may be set already here 
                    devices.Add(advert.BluetoothAddress, advert.Advertisement.LocalName);
                }
                else
                {
                    Console.WriteLine("Found Glucose Service device with unexpected advertising type: " +
                                      advert.AdvertisementType);
                }
            }
            else if (devices.ContainsKey(advert.BluetoothAddress))
            {
                if (advert.AdvertisementType == BluetoothLEAdvertisementType.ScanResponse)
                {
                    
                    // Skip empty scan response
                    if (advert.Advertisement.LocalName == "") return;
                    
                    // Skip repeating scan response
                    if (devices[advert.BluetoothAddress] == advert.Advertisement.LocalName) return;
                    
                    // Skip devices that are not scannable nor connectable - likely an error state
                    if (!isScannable || !isConnectable)
                    {
                        Console.WriteLine("Found non-scannable or non-connectable Glucose Service device");
                        return;
                    }

                    Console.WriteLine("Found Glucose Service device - scan response");

                    Console.WriteLine("Adv device address: " + advert.BluetoothAddress);
                    Console.WriteLine("Adv type:" + advert.AdvertisementType);
                    Console.WriteLine("Adv local name: " + advert.Advertisement.LocalName);
                    Console.WriteLine($"IsScannable: {isScannable}");
                    Console.WriteLine($"IsConnectable: {isConnectable}");


                    
                    // Set local name
                    devices[advert.BluetoothAddress] = advert.Advertisement.LocalName;

                    // Continue scanning until time out, to find all possible devices that provice glucose service
                    // unless device matches name provided 
                    if (advert.Advertisement.LocalName != _providedDeviceLocalName) return;

                    Console.WriteLine("Found named Glucose Service device");

                    foundNamedDevice = true;
                    selectedDeviceBluetoothAddress = advert.BluetoothAddress;

                    tcs.TrySetResult(true);
                }
                else
                {
                    Console.WriteLine("Found Glucose Service device with unexpected advertising type: " +
                                      advert.AdvertisementType);
                }
            }
        };


        // Start watcher and scan
        Console.WriteLine("Scanning for BLE Glucose Service devices for up to " + _scanInterval + " seconds");
        advertisementWatcher.Start();

        await Task.WhenAny(tcs.Task, Task.Delay(TimeSpan.FromSeconds(_scanInterval)));

        if (!foundNamedDevice) {
            if (devices.Count > 0)
            {
                Console.WriteLine("Found Glucose Service devices");
                Console.WriteLine("Choose device to connect to:");
                var i = 1;
                foreach (var device in devices)
                {
                    Console.WriteLine($"[{i++}]: {device.Value}");
                }

                Console.Write("> ");
                if (int.TryParse(Console.ReadLine(), out var numSelected))
                {
                    if (numSelected <= 0 || numSelected > devices.Count)
                    {
                        Console.WriteLine("Invalid number provided");
                    }
                    else
                    {
                        var selectedDevice = devices.ElementAt(numSelected - 1);
                        selectedDeviceBluetoothAddress = selectedDevice.Key;
                    }
                }
                else
                {
                    Console.WriteLine("Invalid number provided");
                }
            }
            else
            {
                Console.WriteLine("No glucose service devices found");
                return;
            }
        }

        // Handle watcher shutdown, if not called in callback / no service found
        if (!advertisementWatcher.Status.Equals(DeviceWatcherStatus.Stopped))
        {
            // Console.WriteLine("BLE device watcher stopping.");
            advertisementWatcher.Stop();
        }

        Console.WriteLine("Selected device: " + selectedDeviceBluetoothAddress + ", name: " + devices[selectedDeviceBluetoothAddress]);
        
        
        if (selectedDeviceBluetoothAddress != 0)
        {
            string _outputFileName = CreateFileName(devices[selectedDeviceBluetoothAddress]);
            Console.WriteLine("Connecting to Glucose Service device '" + _providedDeviceLocalName + "'");
            await ReadGlucoseServiceDevice(selectedDeviceBluetoothAddress, _outputFileName);
            Console.WriteLine("Wrote data to file '" + _outputFileName + "'");
        }

        
        // Read values from device, write to file
        //var outputFileName = CreateFileName();

        // TODO: handle IO exceptions 
        //File.Delete(outputFileName);

        //Console.WriteLine("Wrote data to file '" + outputFileName + "'");
    }


    private static void ConnectAndReadDevice(ulong bluetoothAddress)
    {
        var connectedDevice = BluetoothLEDevice.FromBluetoothAddressAsync(bluetoothAddress).GetAwaiter().GetResult();

        if (connectedDevice == null)
        {
            Console.WriteLine("Failed to connect to device.");
            return;
        }

        ReadDeviceName(connectedDevice);
        ReadAppearance(connectedDevice);
        ReadDeviceInformation(connectedDevice);
        ReadGatt(connectedDevice);


        var servicesResult = connectedDevice
            .GetGattServicesForUuidAsync(GlucoseServiceUuid, BluetoothCacheMode.Uncached)
            .GetAwaiter().GetResult();
        if (servicesResult.Status != GattCommunicationStatus.Success || servicesResult.Services.Count == 0)
        {
            Console.WriteLine("Current Time Service not found on device.");
            return;
        }

        var service = servicesResult.Services[0];
        var charsResult = service.GetCharacteristicsForUuidAsync(CtsCharacteristicUuid).GetAwaiter().GetResult();
        if (charsResult.Status != GattCommunicationStatus.Success || charsResult.Characteristics.Count == 0)
        {
            Console.WriteLine("Current Time Characteristic not found.");
            return;
        }

        // Console.WriteLine("Found Current Time Characteristic");

        var timeCharacteristic = charsResult.Characteristics[0];

        PrintCharacteristicFlags(timeCharacteristic);


        var readResult = timeCharacteristic.ReadValueAsync(BluetoothCacheMode.Uncached).GetAwaiter().GetResult();

        // if (readResult.Status == GattCommunicationStatus.Success)
        // {
        //     // Console.WriteLine("Value read length: " + readResult.Value.Length);
        //     var updatedTime = ParseCurrentTime(readResult.Value);
        //     Console.WriteLine($"Current Time read: {updatedTime:yyyy-MM-dd HH:mm:ss.fff}");
        // }
        //
        //
        //
        //
        //
        // timeCharacteristic.ValueChanged += timeCharacteristic_ValueChanged;

        var status = timeCharacteristic.WriteClientCharacteristicConfigurationDescriptorAsync(
            GattClientCharacteristicConfigurationDescriptorValue.Notify).GetAwaiter().GetResult();

        Console.WriteLine($"Current Time write notity: {status}");

        Task.Delay(TimeSpan.FromSeconds(120)).GetAwaiter().GetResult();

        status = timeCharacteristic.WriteClientCharacteristicConfigurationDescriptorAsync(
            GattClientCharacteristicConfigurationDescriptorValue.None).GetAwaiter().GetResult();

        Console.WriteLine($"Current Time write none: {status}");


        connectedDevice.Dispose();
    }


    private static async Task ReadGlucoseServiceDevice(ulong bluetoothAddress, string outputFileName)
    {
        var connectedDevice = await BluetoothLEDevice.FromBluetoothAddressAsync(bluetoothAddress);

        if (connectedDevice == null)
        {
            Console.WriteLine("Failed to connect to device.");
            return;
        }


        ReadDeviceName(connectedDevice);
        ReadAppearance(connectedDevice);
        ReadDeviceInformation(connectedDevice);
        //ReadSpecial(connectedDevice, "00000000-0002-11e2-9e96-0800200c9a66", "00001021-0002-11e2-9e96-0800200c9a66");
        ReadGatt(connectedDevice);


        // Request access to device
        var deviceAccessStatus = await connectedDevice.RequestAccessAsync();

        if (deviceAccessStatus != DeviceAccessStatus.Allowed)
        {
            Console.WriteLine("Failed to access device. Status: " + deviceAccessStatus);
            Environment.Exit(1);
        }

        // Pair device, if not already paired
        await HandlePairing(connectedDevice);


        // Get GATT services in uncached mode
        var result = await connectedDevice.GetGattServicesAsync(BluetoothCacheMode.Uncached);

        if (result.Status != GattCommunicationStatus.Success)
        {
            Console.WriteLine("Failed to communicate with device");
            Console.WriteLine("Status: " + result.Status);
            Environment.Exit(1);
        }


        // Find BT Glucose Service and characteristics
        //
        // GATT specified in core specification:
        // https://www.bluetooth.com/specifications/specs/core-specification-amended-4-2/

        // Protocol requirements specified in:
        // https://www.bluetooth.com/specifications/specs/gls-1-0-1/
        //
        // UUIDs specified in:
        // https://www.bluetooth.com/specifications/assigned-numbers/


        GattCharacteristic? recordAccessControlPointCharacteristic = null;
        GattCharacteristic? glucoseMeasurementCharacteristic = null;
        GattCharacteristic? glucoseMeasurementContextCharacteristic = null;

        var foundGlucoseService = false;
        foreach (var service in result.Services)
            if (service.Uuid.ToString().Equals(glucoseServiceUuid))
            {
                Console.WriteLine("Found glucose service");
                foundGlucoseService = true;

                // Request access
                var serviceAccessStatus = await service.RequestAccessAsync();

                if (serviceAccessStatus != DeviceAccessStatus.Allowed)
                {
                    Console.WriteLine("Failed to access service. Status: " + serviceAccessStatus);
                    Environment.Exit(1);
                }

                // Open service
                var gattOpenStatus = await service.OpenAsync(GattSharingMode.SharedReadOnly);

                if (gattOpenStatus != GattOpenStatus.Success && gattOpenStatus != GattOpenStatus.AlreadyOpened)
                {
                    Console.WriteLine("Failed to open service. Status: " + gattOpenStatus);
                    Environment.Exit(1);
                }

                // Read available characteristics
                var characteristicsResult = await service.GetCharacteristicsAsync(BluetoothCacheMode.Uncached);

                if (characteristicsResult.Status != GattCommunicationStatus.Success)
                {
                    Console.WriteLine("Failed to acquire characteristics. Status: " + characteristicsResult.Status);
                    Environment.Exit(1);
                }

                foreach (var characteristic in characteristicsResult.Characteristics)
                {
                    switch (characteristic.Uuid.ToString())
                    {
                        case recordAccessControlPointCharacteristicUuid:
                            recordAccessControlPointCharacteristic = characteristic;
                            break;
                        case glucoseMeasurementCharacteristicUuid:
                            glucoseMeasurementCharacteristic = characteristic;
                            break;
                        case glucoseMeasurementContextCharacteristicUuid:
                            glucoseMeasurementContextCharacteristic = characteristic;
                            break;
                    }
                }
            }

        // Check that glucose service and characteristics are found
        if (!foundGlucoseService || recordAccessControlPointCharacteristic == null ||
            glucoseMeasurementCharacteristic == null)
        {
            Console.WriteLine("Failed to find glucose service and/or characteristics");
            Environment.Exit(1);
        }


        // TODO: test glucose feature characteristic


        // Turn on indicate on record access control point 

        // Device must be paired or an exception is thrown here
        var writeresult =
            await recordAccessControlPointCharacteristic.WriteClientCharacteristicConfigurationDescriptorAsync(
                GattClientCharacteristicConfigurationDescriptorValue.Indicate);

        if (writeresult != GattCommunicationStatus.Success)
        {
            Console.WriteLine(
                "Bad ClientCharacteristicConfigurationDescriptor write - RecordAccessControlPointCharacteristic");
            Environment.Exit(1);
        }


        // Turn on notify on glucose measurement
        writeresult =
            await glucoseMeasurementCharacteristic.WriteClientCharacteristicConfigurationDescriptorAsync(
                GattClientCharacteristicConfigurationDescriptorValue.Notify);
        if (writeresult != GattCommunicationStatus.Success)
        {
            Console.WriteLine(
                "Bad ClientCharacteristicConfigurationDescriptor write - GlucoseMeasurementCharacteristic");
            Environment.Exit(1);
        }

        if (glucoseMeasurementContextCharacteristic != null)
        {
            // Turn on notify on glucose measurement context
            writeresult =
                await glucoseMeasurementContextCharacteristic.WriteClientCharacteristicConfigurationDescriptorAsync(
                    GattClientCharacteristicConfigurationDescriptorValue.Notify);
            if (writeresult != GattCommunicationStatus.Success)
            {
                Console.WriteLine(
                    "Bad ClientCharacteristicConfigurationDescriptor write - GlucoseMeasurementContextCharacteristic");
                Environment.Exit(1);
            }
        }

        // Add callback handlers
        glucoseMeasurementCharacteristic.ValueChanged += GlucoseMeasurementCharacteristic_ValueChanged;
        recordAccessControlPointCharacteristic.ValueChanged += RecordAccessControlPointCharacteristic_ValueChanged;
        if (glucoseMeasurementContextCharacteristic != null)
        {
            glucoseMeasurementContextCharacteristic.ValueChanged +=
                GlucoseMeasurementContextCharacteristic_ValueChanged;
        }

        // Request all records
        // See 3.4.2 RACP Procedure Requirements
        // Send [1,1] to record access control point - op code: Report Stored Records, operator: All records 

        byte[] send = [1, 1];
        DataWriter writer = new();
        writer.WriteBytes(send);

        var gattWriteResult =
            await recordAccessControlPointCharacteristic.WriteValueWithResultAsync(writer.DetachBuffer(),
                GattWriteOption.WriteWithResponse);

        if (gattWriteResult.Status != GattCommunicationStatus.Success)
        {
            Console.WriteLine(
                "Failed write request to RecordAccessControlPointCharacteristic. Failure to request data from device / characteristic.");
            Environment.Exit(1);
        }

        Console.WriteLine("Awaiting data from device. Waiting " + _scanInterval + " seconds");

        // TODO: consider separate timeout for receiving data
        Task.Delay(_scanInterval * 1000).Wait();

        // TODO: Check to see if turning off indicate and notify matters 
        // Clean-up
        // Turn off indicate on record access control point
        await recordAccessControlPointCharacteristic.WriteClientCharacteristicConfigurationDescriptorAsync(
            GattClientCharacteristicConfigurationDescriptorValue.None);

        // Turn off notify on glucose measurement
        await glucoseMeasurementCharacteristic.WriteClientCharacteristicConfigurationDescriptorAsync(
            GattClientCharacteristicConfigurationDescriptorValue.None);

        // Turn off notify on glucose measurement context
        if (glucoseMeasurementContextCharacteristic != null)
        {
            await glucoseMeasurementContextCharacteristic.WriteClientCharacteristicConfigurationDescriptorAsync(
                GattClientCharacteristicConfigurationDescriptorValue.None);
        }


        // Write results to file

        var outputWriter = new StreamWriter(outputFileName);

        // TODO: evaluate header data correctness
        // Write header
        await outputWriter.WriteLineAsync("date_time,mmol_l,meal_ctx");

        // Write all received records to file
        foreach (var record in Measurements.Values)
            await outputWriter.WriteLineAsync(record.Item1?.ToString("yyyy-MM-dd HH:mm:ss") + ", " + record.Item2 +
                                              (record.Item3 ? ", " + record.Item4 : ""));

        await outputWriter.FlushAsync();
        outputWriter.Close();
    }

    private static async Task HandlePairing(BluetoothLEDevice bluetoothLeDevice)
    {
        if (bluetoothLeDevice.DeviceInformation.Pairing.IsPaired)
        {
            Console.WriteLine("Device already paired");
        }
        else
        {
            Console.WriteLine("Attempting to pair device. Activate pairing on device");
            Console.WriteLine("Press enter to continue.");
            Console.ReadLine();

            // TODO: consider need for vendor-specific pairing kinds and protection levels
            const DevicePairingKinds ceremonySelected = DevicePairingKinds.ProvidePin;
            const DevicePairingProtectionLevel protectionLevel =
                DevicePairingProtectionLevel.EncryptionAndAuthentication;

            var customPairing = bluetoothLeDevice.DeviceInformation.Pairing.Custom;

            // setup callback handler
            customPairing.PairingRequested += PairingRequestedHandler;

            var devicePairingResult = await customPairing.PairAsync(ceremonySelected, protectionLevel);

            if (devicePairingResult.Status != DevicePairingResultStatus.Paired)
            {
                Console.WriteLine("Failed to pair device. Status: " + devicePairingResult.Status);
                Environment.Exit(1);
            }
        }
    }


    // Handle receiving meal context data from device 
    private static void GlucoseMeasurementContextCharacteristic_ValueChanged(GattCharacteristic sender,
        GattValueChangedEventArgs args)
    {
        //Console.WriteLine("GlucoseMeasurementContextCharacteristic_ValueChanged");
        
        // TODO: find alternative to CryptographicBuffer.CopyToByteArray
        CryptographicBuffer.CopyToByteArray(args.CharacteristicValue, out var data);

        // Data defined in Glucose Service Bluetooth® Service Specification
        // https://www.bluetooth.com/specifications/specs/glucose-service-1-0-1/
        // 3.2. Glucose Measurement Context

        // ignore flags byte, for now, see 3.2.1.1. Flags Field
        // var flags = data[0];
        // TODO: check flag bit to determine context value type

        // Sequence number is 2 octets, little endian order
        // See 3.1.1.2. Sequence Number Field and 1.6 Byte Transmission Order
        // Convert to unsigned 16 bit integer
        var seqNo = data[1] | (data[2] << 8);

        // Assuming context value is the meal context, for now
        // See 3.2.1.5. Meal Field 
        var mealCtxValue = data[3];

        // TODO: document official specification of meal context values
        var mealCtx = mealCtxValue switch
        {
            1 => "Preprandial",
            2 => "Postprandial",
            3 => "Fasting",
            4 => "Casual",
            5 => "Bedtime",
            _ => "unknown"
        };

        // update / replace measurement tuple with meal context value
        if (Measurements.TryGetValue(seqNo, out var mvalue))
        {
            var (timestamp, value, _, _) = mvalue;
            Measurements[seqNo] = (timestamp, value, true, mealCtx);
        }
        else
        {
            // add new empty measurement tuple with meal context value if received before measurement data
            Measurements.Add(seqNo, (null, null, true, mealCtx));
        }
    }

    // Handle response to requesting all records from RecordAccessControlPointCharacteristic
    private static void RecordAccessControlPointCharacteristic_ValueChanged(GattCharacteristic sender,
        GattValueChangedEventArgs args)
    {
        // See 3.4.3.4. Report Stored Records procedure
        // Expect Response Code Op Code and Response Code Value in the Operand set to Success.
        // See Table 3.2. RACP Procedure Requirements for expected response codes and values

        CryptographicBuffer.CopyToByteArray(args.CharacteristicValue, out var data);

        // Verify response
        if (data[0] != 6 && data[1] != 0 && data[2] != 1 && data[3] != 1)
            Console.WriteLine("Unexpected response from RecordAccessControlPoint: " + BitConverter.ToString(data));
    }


    // Handle receiving glucose measurement from device 
    private static void GlucoseMeasurementCharacteristic_ValueChanged(GattCharacteristic sender,
        GattValueChangedEventArgs args)
    {
        CryptographicBuffer.CopyToByteArray(args.CharacteristicValue, out var data);

        var (seqNo, timestamp, glucose, recordIncludesContextInformation) = ConvertMeasurementRecord(data);

        if (Measurements.TryGetValue(seqNo, out var value))
        {
            // update if measurement meal context is received and stored before measurement
            var (_, _, _, ctx) = value;
            Measurements[seqNo] = (timestamp, glucose, true, ctx);
        }
        else
        {
            // add new measurement, without meal context
            Measurements.Add(seqNo, (timestamp, glucose, recordIncludesContextInformation, null));
        }
    }


    // Convert measurement data record to tuple
    private static (int seqNo, DateTime timestamp, float glucose, bool recordIncludesContextInformation)
        ConvertMeasurementRecord(byte[] data)
    {
        // See 3.1 Glucose Measurement

        // Read flag octet
        // See 3.1.1.1 Flags Field
        var flags = data[0];

        var timeOffsetFieldPresent = (flags & 1) == 1;

        // TODO: check Type-Sample
        // See 3.1.1.5 Glucose Concentration Field and Type-Sample Location Field
        var glucoseConcentrationAndTypeSampleLocationPresent = (flags & 2) == 2;
        // var typeSample = data[12]; // or data[14] if timeOffsetFieldPresent == true
        // var type = typeSample >>> 4;
        // var sample = typeSample & 0x0F;

        // TODO: check unit flag, for now assumes mmol/L
        // See 3.1.1.5 Glucose Concentration Field and Type-Sample Location Field
        var glucoseConcentrationInUnitsOfMmolPerL = (flags & 4) == 4;

        // TODO: check glucose feature characteristic
        // See 3.1.1.6 Sensor Status Annunciation Field and 3.3 Glucose Feature
        var sensorStatusAnnunciationFieldPresent = (flags & 8) == 8;

        // TODO: consider if this is redundant
        var recordIncludesContextInformation = (flags & 16) == 16;


        // Sequence number is 2 octets, little endian order
        // See 3.1.1.2. Sequence Number Field and 1.6 Byte Transmission Order
        // Convert to unsigned 16 bit integer
        var seqNo = data[1] | (data[2] << 8);


        // Read time stamp
        // See 3.1.1.3 Base Time Field
        var year = data[3] | (data[4] << 8); // 2 octets, little endian
        var month = data[5];
        var day = data[6];
        var hour = data[7];
        var minute = data[8];
        var second = data[9];

        DateTime timestamp = new(year, month, day, hour, minute, second, DateTimeKind.Local);

        if (timeOffsetFieldPresent)
        {
            var timeOffset = data[10] | (data[11] << 8);
            timestamp = timestamp.AddMinutes(timeOffset);
        }


        // Read glucose concentration
        // See 3.1.1.5 Glucose Concentration Field and Type-Sample Location Field
        // Two octets are read using low endian order then converted from SFLOAT / MedFloat16 to float
        float glucoseConcentration;

        glucoseConcentration = timeOffsetFieldPresent
            ? ConvertMedFloat16(data[13], data[12])
            : ConvertMedFloat16(data[11], data[10]);

        return (seqNo, timestamp, glucoseConcentration, recordIncludesContextInformation);
    }

    // Read SFLOAT / MedFloat16 to float
    // See 3.1.1.5 Glucose Concentration Field and Type-Sample Location Field
    //
    // See ISO/IEEE Std. 11073-20601-2008:
    // See A.2.10 Short floating point type (SFLOAT-Type) data type:
    // "The 16-bit value contains a 4-bit exponent to base 10, followed by a 12-bit mantissa. Each is in twos-complement form"
    // See F.7 Short floating point data structure – SFLOAT-Type
    // and F.8 Expression of precision of floating point numbers
    private static float ConvertMedFloat16(byte hi, byte lo)
    {
        // Get exponent from hi byte, handling sign in conversion
        var exp = hi >>> 7 == 1 ? -(((byte)~hi >>> 4) + 1) : hi >>> 4;
        // Get mantissa from lo + hi 4 bits
        var mantissa = lo | ((hi & 0x0F) << 8);
        // Convert to float, adjusting exponent, assumes value is in mol/L - converting to mmol/L
        var val = (float)(mantissa * Math.Pow(10, exp + 3));

        return val;
    }

    // event / callback handler for PIN-provided pairing
    private static void PairingRequestedHandler(DeviceInformationCustomPairing sender,
        DevicePairingRequestedEventArgs args)
    {
        Console.Write("Provide PIN: ");
        var pin = Console.ReadLine();
        args.Accept(pin);
    }

    // TODO: To be considered used later
    private static string GlucoseFeatureString(byte[]? data)
    {
        if (data is null || data.Length != 2) return "invalid";

        var lowBatteryDetectionDuringMeasurementSupport = (data[0] & (1 << 0)) != 0;
        var sensorMalfunctionDetectionSupport = (data[0] & (1 << 1)) != 0;
        var sensorSampleSizeSupport = (data[0] & (1 << 2)) != 0;
        var sensorStripInsertionErrorDetectionSupport = (data[0] & (1 << 3)) != 0;
        var sensorStripTypeErrorDetectionSupport = (data[0] & (1 << 4)) != 0;
        var sensorResultHighLowDetectionSupport = (data[0] & (1 << 5)) != 0;
        var sensorTemperatureHighLowDetectionSupport = (data[0] & (1 << 6)) != 0;
        var sensorReadInterruptDetectionSupport = (data[0] & (1 << 7)) != 0;
        var generalDeviceFaultSupport = (data[1] & (1 << 0)) != 0;
        var timeFaultSupport = (data[1] & (1 << 1)) != 0;
        var multipleBondSupport = (data[1] & (1 << 2)) != 0;
        var reserved1 = (data[1] & (1 << 3)) != 0;
        var reserved2 = (data[1] & (1 << 4)) != 0;
        var reserved3 = (data[1] & (1 << 5)) != 0;
        var reserved4 = (data[1] & (1 << 6)) != 0;
        var reserved5 = (data[1] & (1 << 7)) != 0;

        return "[" + lowBatteryDetectionDuringMeasurementSupport
                   + "," + sensorMalfunctionDetectionSupport
                   + "," + sensorSampleSizeSupport
                   + "," + sensorStripInsertionErrorDetectionSupport
                   + "," + sensorStripTypeErrorDetectionSupport
                   + "," + sensorResultHighLowDetectionSupport
                   + "," + sensorTemperatureHighLowDetectionSupport
                   + "," + sensorReadInterruptDetectionSupport
                   + "," + generalDeviceFaultSupport
                   + "," + timeFaultSupport
                   + "," + multipleBondSupport
                   + "," + reserved1
                   + "," + reserved2
                   + "," + reserved3
                   + "," + reserved4
                   + "," + reserved5
                   + "]";
    }

    private static string CreateFileName(string deviceName)
    {
        var currentDateTime = DateTime.Today;
        return (deviceName != "" ? deviceName : "glucose_data") + "_" + currentDateTime.Year + "-" + currentDateTime.Month + "-" + currentDateTime.Day +
               ".csv";
    }


    private static void PrintCharacteristicFlags(GattCharacteristic characteristic)
    {
        if (characteristic.CharacteristicProperties.HasFlag(GattCharacteristicProperties.Notify))
        {
            Console.WriteLine("Characteristic supports notifications.");
        }

        if (characteristic.CharacteristicProperties.HasFlag(GattCharacteristicProperties.Read))
        {
            Console.WriteLine("Characteristic supports read.");
        }

        if (characteristic.CharacteristicProperties.HasFlag(GattCharacteristicProperties.Write))
        {
            Console.WriteLine("Characteristic supports write.");
        }

        if (characteristic.CharacteristicProperties.HasFlag(GattCharacteristicProperties.Broadcast))
        {
            Console.WriteLine("Characteristic supports broadcast.");
        }

        if (characteristic.CharacteristicProperties.HasFlag(GattCharacteristicProperties.Indicate))
        {
            Console.WriteLine("Characteristic supports indicate.");
        }

        if (characteristic.CharacteristicProperties.HasFlag(GattCharacteristicProperties.WriteWithoutResponse))
        {
            Console.WriteLine("Characteristic supports write without response.");
        }

        if (characteristic.CharacteristicProperties.HasFlag(GattCharacteristicProperties.AuthenticatedSignedWrites))
        {
            Console.WriteLine("Characteristic supports authenticated signed-writes.");
        }

        if (characteristic.CharacteristicProperties.HasFlag(GattCharacteristicProperties.ExtendedProperties))
        {
            Console.WriteLine("Characteristic supports extended properties.");
        }

        if (characteristic.CharacteristicProperties.HasFlag(GattCharacteristicProperties.ReliableWrites))
        {
            Console.WriteLine("Characteristic supports reliable writes.");
        }

        if (characteristic.CharacteristicProperties.HasFlag(GattCharacteristicProperties.WritableAuxiliaries))
        {
            Console.WriteLine("Characteristic supports writable auxiliaries.");
        }
    }

    private static void ReadGatt(BluetoothLEDevice connectedDevice)
    {
        GattDeviceServicesResult gattDeviceServicesResult =
            connectedDevice.GetGattServicesAsync(BluetoothCacheMode.Uncached).GetAwaiter().GetResult();
        if (gattDeviceServicesResult.Status != GattCommunicationStatus.Success)
        {
            Console.WriteLine($"Service discovery failed: {gattDeviceServicesResult.Status}");
            return;
        }


        foreach (GattDeviceService gattDeviceService in gattDeviceServicesResult.Services)
        {
            Console.WriteLine($"Service UUID: {gattDeviceService.Uuid}");

            // Discover characteristics for each service
            GattCharacteristicsResult gattCharacteristicsResult = gattDeviceService
                .GetCharacteristicsAsync(BluetoothCacheMode.Uncached).GetAwaiter().GetResult();
            if (gattCharacteristicsResult.Status == GattCommunicationStatus.Success)
            {
                foreach (GattCharacteristic gattCharacteristic in gattCharacteristicsResult.Characteristics)
                {
                    Console.WriteLine($"  ├─ Characteristic UUID: {gattCharacteristic.Uuid}");
                    Console.WriteLine($"  │  Properties: {gattCharacteristic.CharacteristicProperties}");

                    GattDescriptorsResult descResult =
                        gattCharacteristic.GetDescriptorsAsync(BluetoothCacheMode.Uncached).GetAwaiter().GetResult();
                    if (descResult.Status == GattCommunicationStatus.Success)
                    {
                        foreach (GattDescriptor descriptor in descResult.Descriptors)
                        {
                            Console.WriteLine($"  │    └─ Descriptor UUID: {descriptor.Uuid}");
                        }
                    }
                }
            }
        }
    }


    private static void ReadDeviceName(BluetoothLEDevice connectedDevice)
    {
        Guid genericAccessServiceUuid = new Guid("00001800-0000-1000-8000-00805f9b34fb");
        Guid deviceNameCharacteristicUuid = BluetoothUuidHelper.FromShortId(0x2A00);

        Console.WriteLine("Reading Device Name Characteristic: " + deviceNameCharacteristicUuid);

        var servicesResult = connectedDevice
            .GetGattServicesForUuidAsync(genericAccessServiceUuid, BluetoothCacheMode.Uncached)
            .GetAwaiter().GetResult();
        if (servicesResult.Status != GattCommunicationStatus.Success || servicesResult.Services.Count == 0)
        {
            Console.WriteLine("Generic Access Service not found on device.");
            return;
        }

        var service = servicesResult.Services[0];
        var charsResult = service.GetCharacteristicsForUuidAsync(deviceNameCharacteristicUuid).GetAwaiter().GetResult();
        if (charsResult.Status != GattCommunicationStatus.Success || charsResult.Characteristics.Count == 0)
        {
            Console.WriteLine("Device Name Characteristic not found.");
            return;
        }


        var deviceNameCharacteristic = charsResult.Characteristics[0];

        PrintCharacteristicFlags(deviceNameCharacteristic);


        var readResult = deviceNameCharacteristic.ReadValueAsync(BluetoothCacheMode.Uncached).GetAwaiter().GetResult();

        if (readResult.Status == GattCommunicationStatus.Success)
        {
            // Console.WriteLine("Value read length: " + readResult.Value.Length);
            using (var dataReader = DataReader.FromBuffer(readResult.Value))
            {
                // Set encoding (Utf8 is most common; also supports Utf16LE and Utf16BE)
                dataReader.UnicodeEncoding = UnicodeEncoding.Utf8;
                Console.WriteLine("Device name: " + dataReader.ReadString(readResult.Value.Length));
            }
        }
    }


    private static void ReadAppearance(BluetoothLEDevice connectedDevice)
    {
        Guid genericAccessServiceUuid = new Guid("00001800-0000-1000-8000-00805f9b34fb");
        Guid appearanceCharacteristicUuid = BluetoothUuidHelper.FromShortId(0x2A01);

        Console.WriteLine("Reading Appearance Characteristic: " + appearanceCharacteristicUuid);

        var servicesResult = connectedDevice
            .GetGattServicesForUuidAsync(genericAccessServiceUuid, BluetoothCacheMode.Uncached)
            .GetAwaiter().GetResult();
        if (servicesResult.Status != GattCommunicationStatus.Success || servicesResult.Services.Count == 0)
        {
            Console.WriteLine("Generic Access Service not found on device.");
            return;
        }

        var service = servicesResult.Services[0];
        var charsResult = service.GetCharacteristicsForUuidAsync(appearanceCharacteristicUuid).GetAwaiter().GetResult();
        if (charsResult.Status != GattCommunicationStatus.Success || charsResult.Characteristics.Count == 0)
        {
            Console.WriteLine("Appearance Characteristic not found.");
            return;
        }


        var appearanceCharacteristic = charsResult.Characteristics[0];

        PrintCharacteristicFlags(appearanceCharacteristic);


        var readResult = appearanceCharacteristic.ReadValueAsync(BluetoothCacheMode.Uncached).GetAwaiter().GetResult();

        if (readResult.Status == GattCommunicationStatus.Success)
        {
            //Console.WriteLine("Value read length: " + readResult.Value.Length);
            byte[] bytes = readResult.Value.ToArray();
            string hex = Convert.ToHexString(bytes);
            Console.WriteLine("Bytes received: " + hex);
            int value = bytes[0] | (bytes[1] << 8);
            Console.WriteLine("Appearance Value: " + value);
        }
    }

    private static void ReadDeviceInformation(BluetoothLEDevice connectedDevice)
    {
        Guid deviceInformationServiceUuid = BluetoothUuidHelper.FromShortId(0x180A);

        Guid manufacturerNameStringCharacteristicUuid = BluetoothUuidHelper.FromShortId(0x2A29);
        Guid modelNumberStringCharacteristicUuid = BluetoothUuidHelper.FromShortId(0x2A24);
        Guid serialNumberStringCharacteristicUuid = BluetoothUuidHelper.FromShortId(0x2A25);
        Guid hardwareRevisionStringCharacteristicUuid = BluetoothUuidHelper.FromShortId(0x2A27);
        Guid firmwareRevisionStringCharacteristicUuid = BluetoothUuidHelper.FromShortId(0x2A26);
        Guid softwareRevisionStringCharacteristicUuid = BluetoothUuidHelper.FromShortId(0x2A28);
        Guid systemIdCharacteristicUuid = BluetoothUuidHelper.FromShortId(0x2A23);
        Guid ieee1107320601RegulatoryCertificationDataListCharacteristicUuid = BluetoothUuidHelper.FromShortId(0x2A2A);
        Guid pnpIdCharacteristicUuid = BluetoothUuidHelper.FromShortId(0x2A50);
        Guid udiForMedicalDevicesCharacteristicUuid = BluetoothUuidHelper.FromShortId(0x2BFF);


        Console.WriteLine("Reading Device Information Service characteristics:");

        var servicesResult = connectedDevice
            .GetGattServicesForUuidAsync(deviceInformationServiceUuid, BluetoothCacheMode.Uncached)
            .GetAwaiter().GetResult();
        if (servicesResult.Status != GattCommunicationStatus.Success || servicesResult.Services.Count == 0)
        {
            Console.WriteLine("Device Information Service not found on device.");
            return;
        }

        var service = servicesResult.Services[0];

        PrintCharacteristic(service, manufacturerNameStringCharacteristicUuid, "Manufacturer Name String");
        PrintCharacteristic(service, modelNumberStringCharacteristicUuid, "Model Number String");
        PrintCharacteristic(service, serialNumberStringCharacteristicUuid, "Serial Number String");
        PrintCharacteristic(service, hardwareRevisionStringCharacteristicUuid, "Hardware Revision String");
        PrintCharacteristic(service, firmwareRevisionStringCharacteristicUuid, "Firmware Revision String");
        PrintCharacteristic(service, softwareRevisionStringCharacteristicUuid, "Software Revision String");
        PrintCharacteristic(service, systemIdCharacteristicUuid, "System ID");
        PrintCharacteristic(service, ieee1107320601RegulatoryCertificationDataListCharacteristicUuid,
            "IEEE 11073:20601 Regulatory Certification Data List");
        PrintCharacteristic(service, pnpIdCharacteristicUuid, "PnP ID");
        PrintCharacteristic(service, udiForMedicalDevicesCharacteristicUuid, "UDI For Medical Devices");
    }

    private static void PrintCharacteristic(GattDeviceService service, Guid characteristicUuid,
        string description)
    {
        var charsResult = service.GetCharacteristicsForUuidAsync(characteristicUuid).GetAwaiter().GetResult();
        if (charsResult.Status != GattCommunicationStatus.Success || charsResult.Characteristics.Count == 0)
        {
            Console.WriteLine("Characteristic not found for " + description + " : " + characteristicUuid);
            return;
        }


        var characteristic = charsResult.Characteristics[0];

        PrintCharacteristicFlags(characteristic);


        var readResult = characteristic.ReadValueAsync(BluetoothCacheMode.Uncached).GetAwaiter().GetResult();

        if (readResult.Status == GattCommunicationStatus.Success)
        {
            //Console.WriteLine("Value read length: " + readResult.Value.Length);
            byte[] bytes = readResult.Value.ToArray();
            string hex = Convert.ToHexString(bytes);
            Console.WriteLine(description + " Characteristic hex values: " + hex);
            Console.WriteLine(description + " Characteristic value: " + Encoding.UTF8.GetString(bytes));
        }
        else
        {
            Console.WriteLine("Characteristic not found for " + description + " : " + characteristicUuid +
                              ", read result: " + readResult.Status + ", error: " + readResult.ProtocolError);
        }
    }


    private static void ReadSpecial(BluetoothLEDevice connectedDevice, string serviceUuid, string characteristicUuid)
    {
        Guid specialServiceUuid = new Guid(serviceUuid);

        Guid specialCharacteristicUuid = new Guid(characteristicUuid);

        Console.WriteLine("Reading special Service characteristics:");

        var servicesResult = connectedDevice
            .GetGattServicesForUuidAsync(specialServiceUuid, BluetoothCacheMode.Uncached)
            .GetAwaiter().GetResult();
        if (servicesResult.Status != GattCommunicationStatus.Success || servicesResult.Services.Count == 0)
        {
            Console.WriteLine("Special Service not found on device.");
            return;
        }

        var service = servicesResult.Services[0];

        PrintCharacteristic(service, specialCharacteristicUuid, "Special Characteristic");
    }
}