using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Devices.Enumeration;
using Windows.Security.Cryptography;
using Windows.Storage.Streams;

namespace read_bt_glucose_meter_cs_app.bt_glucose_meter_cs;

// TODO: document Bluetooth specification references
// TODO: declare allBT specification IDs as const
// TODO: make scan and read interval a command-line argument
// TODO: consider making output filename a command-line argument 

public static class ReadGlucoseMeterData
{
    
    // Interval in seconds to scan for device and to read data
    private const int ScanInterval = 10;
    
    // Data structure to hold all read measurements from device
    private static readonly Dictionary<int, (DateTime?, float?, bool, string?)>
        Measurements = []; // seqno, (timestamp, measurement, hasMealCtx, mealCtx)


    public static async Task Main()
    {
        
        // Define Association Endpoint (AEP) service properties to request
        // https://learn.microsoft.com/en-gb/windows/win32/properties/devices-bumper
        
        // TODO: consider reading vendor ID for improved information to user
        // Use properties:
        // "System.DeviceInterface.Bluetooth.VendorId",
        // "System.DeviceInterface.Bluetooth.VendorIdSource",
        //
        // Vendor ID source: https://learn.microsoft.com/en-us/windows/win32/properties/props-system-deviceinterface-bluetooth-vendoridsource
        // 0x01 => Bluetooth SIG assigned vendor ID
        // Vendor IDs found in https://www.bluetooth.com/specifications/assigned-numbers/ (chapter 7 - Company Identifiers)
        // Contour Next device is vendor ID 359 = 0x0167, Ascensia Diabetes Care US Inc. 
        
        
        // define required endpoint properties
        string[] requestedProperties =
        [
            "System.Devices.Aep.DeviceAddress",
            "System.Devices.Aep.Bluetooth.Le.Appearance",
            "System.Devices.Aep.Bluetooth.Le.Appearance.Category",
            "System.Devices.Aep.Bluetooth.Le.Appearance.Subcategory",
        ];

        
        // Discover Bluetooth LE devices
        // https://learn.microsoft.com/en-us/windows/uwp/devices-sensors/aep-service-class-ids
        //
        // Set up Advanced Query Syntax (AQS) filter using protocol ID for Bluetooth LE
        //
        // Bluetooth LE protocol ID: bb7bb05e-5972-42b5-94fc-76eaa7084d49
        
        const string aqsAllBluetoothLeDevices =
            "(System.Devices.Aep.ProtocolId:=\"{bb7bb05e-5972-42b5-94fc-76eaa7084d49}\")";

        // create device watcher
        var deviceWatcher = DeviceInformation.CreateWatcher(
            aqsAllBluetoothLeDevices,
            requestedProperties,
            DeviceInformationKind.AssociationEndpoint);

        DeviceInformation? glucoseDeviceInformation = null;

        // add callback handler for watcher
        deviceWatcher.Added += (sender, info) =>
        {
            // Appearance characteristic defined in Bluetooth Core spec chapter 12.2 APPEARANCE CHARACTERISTIC
            // Appearance values defined in Bluetooth Assigned Numbers spec chapter 2.6 Appearance Values

            // Glucose Meter appearance category ranges are 0x0400 to 0x043F (1024 to 1087)
            // Generic Glucose Meter appearance sub-category values: category = 0x010 (16), subcategory: 0x00 (0)
            
            var appearance = (ushort)info.Properties["System.Devices.Aep.Bluetooth.Le.Appearance"];
            var appearanceCategory = (ushort)info.Properties["System.Devices.Aep.Bluetooth.Le.Appearance.Category"];
            var appearanceSubcategory = (ushort)info.Properties["System.Devices.Aep.Bluetooth.Le.Appearance.Subcategory"];
            
            if (appearance is < 1024 or > 1087 && (appearanceCategory != 16 || appearanceSubcategory != 0)) return;
         
            // Glucose meter found - stops on first device 
            deviceWatcher.Stop();
            glucoseDeviceInformation = info;
            Console.WriteLine("Found device with appearance = Glucose Meter.");
            Console.WriteLine("Name: " + info.Name + " , address: " +
                              info.Properties["System.Devices.Aep.DeviceAddress"]);

        };

        // set up default no-op callbacks
        deviceWatcher.Updated += (sender, info) => { };
        deviceWatcher.Removed += (sender, info) => { };
        deviceWatcher.EnumerationCompleted += (sender, info) => { };

        
        // Start watcher and scan
        Console.WriteLine("Scanning for BLE devices for max " + ScanInterval + " seconds");
        deviceWatcher.Start();
        Task.Delay(ScanInterval * 1000).Wait();

        
        // Handle watcher shutdown, if not called in callback / no glucose meter found
        if (!deviceWatcher.Status.Equals(DeviceWatcherStatus.Stopped))
        {
            Console.WriteLine("BLE device watcher stopping.");
            deviceWatcher.Stop();
        }

        // Check to see if device found and device info received
        if (glucoseDeviceInformation == null)
        {
            Console.WriteLine("Couldn't find glucose meter device.");
            Console.WriteLine("Turn on Bluetooth on your device.");
            Console.WriteLine("If not discoverable, try turning on pairing");
            Console.WriteLine("If you can pair with device manually, in Windows Settings, it should be discoverable");
            Environment.Exit(1);
        }

        // Read values from device, write to file
        var outputFileName = CreateFileName();
        
        // TODO: handle IO exceptions 
        File.Delete(outputFileName);
        
        await ReadContourDevice(glucoseDeviceInformation, outputFileName);
        
        Console.WriteLine("Wrote data to file '" + outputFileName + "'");
    }


    private static async Task<GattDeviceServicesResult> ReadContourDevice(DeviceInformation info, string outputFileName)
    {
        
        // Get device from ID
        var bluetoothLeDevice = await BluetoothLEDevice.FromIdAsync(info.Id);

        // TODO: remove if test is redundant
        // Check device type and category
        if (bluetoothLeDevice.BluetoothDeviceId.IsClassicDevice || bluetoothLeDevice.Appearance.Category != 16 ||
            bluetoothLeDevice.Appearance.SubCategory != 0)
        {
            Console.WriteLine("Invalid device type");
            Environment.Exit(1);
        }

        // Request access to device
        var deviceAccessStatus = await bluetoothLeDevice.RequestAccessAsync();

        if (deviceAccessStatus != DeviceAccessStatus.Allowed)
        {
            Console.WriteLine("Failed to access device. Status: " + deviceAccessStatus);
            Environment.Exit(1);
        }

        // Pair device, if not already paired
        await HandlePairing(bluetoothLeDevice);

        
        // Get GATT services in uncached mode
        var result = await bluetoothLeDevice.GetGattServicesAsync(BluetoothCacheMode.Uncached);

        if (result.Status != GattCommunicationStatus.Success)
        {
            Console.WriteLine("Failed to communicate with device");
            Console.WriteLine("Status: " + result.Status);
            Environment.Exit(1);
        }

        
        // Find BT Glucose Service and characteristics
        //
        // Protocol requirements specified in:
        // https://www.bluetooth.com/specifications/specs/gls-1-0-1/
        //
        // UUIDs specified in:
        // https://www.bluetooth.com/specifications/assigned-numbers/
        
        const string glucoseServiceUuid = "00001808-0000-1000-8000-00805f9b34fb";
        const string recordAccessControlPointCharacteristicUuid = "00002a52-0000-1000-8000-00805f9b34fb";
        const string glucoseMeasurementCharacteristicUuid = "00002a18-0000-1000-8000-00805f9b34fb";
        const string glucoseMeasurementContextCharacteristicUuid = "00002a34-0000-1000-8000-00805f9b34fb";
        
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


        if (!foundGlucoseService || recordAccessControlPointCharacteristic == null ||
            glucoseMeasurementCharacteristic == null || glucoseMeasurementContextCharacteristic == null)
        {
            Console.WriteLine("Failed to find glucose service and/or characteristics");
            Environment.Exit(1);
        }

        
        // Turn on indicate on record access control point 
        
        // Device must be paired or an exception is thrown here
        var writeresult =
            await recordAccessControlPointCharacteristic.WriteClientCharacteristicConfigurationDescriptorAsync(
                GattClientCharacteristicConfigurationDescriptorValue.Indicate);

        if (writeresult != GattCommunicationStatus.Success)
        {
            Console.WriteLine("Bad ClientCharacteristicConfigurationDescriptor write - RecordAccessControlPointCharacteristic");
            Environment.Exit(1);
        }


        // Turn on notify on glucose measurement
        
        writeresult =
            await glucoseMeasurementCharacteristic.WriteClientCharacteristicConfigurationDescriptorAsync(
                GattClientCharacteristicConfigurationDescriptorValue.Notify);
        if (writeresult != GattCommunicationStatus.Success)
        {
            Console.WriteLine("Bad ClientCharacteristicConfigurationDescriptor write - GlucoseMeasurementCharacteristic");
            Environment.Exit(1);
        }

        
        // Turn on notify on glucose measurement context
        
        writeresult =
            await glucoseMeasurementContextCharacteristic.WriteClientCharacteristicConfigurationDescriptorAsync(
                GattClientCharacteristicConfigurationDescriptorValue.Notify);
        if (writeresult != GattCommunicationStatus.Success)
        {
            Console.WriteLine("Bad ClientCharacteristicConfigurationDescriptor write - GlucoseMeasurementContextCharacteristic");
            Environment.Exit(1);
        }

        
        // Add callback handlers
        glucoseMeasurementCharacteristic.ValueChanged += GlucoseMeasurementCharacteristic_ValueChanged;
        glucoseMeasurementContextCharacteristic.ValueChanged += GlucoseMeasurementContextCharacteristic_ValueChanged;
        recordAccessControlPointCharacteristic.ValueChanged += RecordAccessControlPointCharacteristic_ValueChanged;


        // Request all records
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

        Console.WriteLine("Awaiting data from device. Waiting " + ScanInterval + " seconds");

        // TODO: consider separate timeout
        Task.Delay(ScanInterval * 1000).Wait();

        // TODO: Check to see if turning off indicate and notify matters 
        // Clean-up
        // Turn off indicate on record access control point
        await recordAccessControlPointCharacteristic.WriteClientCharacteristicConfigurationDescriptorAsync(
                GattClientCharacteristicConfigurationDescriptorValue.None);
        
        // Turn off notify on glucose measurement
        await glucoseMeasurementCharacteristic.WriteClientCharacteristicConfigurationDescriptorAsync(
                GattClientCharacteristicConfigurationDescriptorValue.None);
        
        // Turn off notify on glucose measurement context
        await glucoseMeasurementContextCharacteristic.WriteClientCharacteristicConfigurationDescriptorAsync(
                GattClientCharacteristicConfigurationDescriptorValue.None);

        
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

        return result;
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
            const DevicePairingProtectionLevel protectionLevel = DevicePairingProtectionLevel.EncryptionAndAuthentication;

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
        // TODO: find alternative to CryptographicBuffer.CopyToByteArray
        CryptographicBuffer.CopyToByteArray(args.CharacteristicValue, out var data);

        // Data defined in Glucose Service Bluetooth® Service Specification
        // 3.2. Glucose Measurement Context
        var flags = data[0]; // ignore flags byte, for now, see 3.2.1.1. Flags Field
        var seqNo = data[1] | (data[2] << 8); // read seq no, see 3.1.1.2. Sequence Number Field
        var mealCtxValue = data[3]; // assumes meal context present, for now, see 3.2.1.5. Meal Field 

        // TODO: document offical specification of meal context values
        var mealCtx = mealCtxValue switch
        {
            1 => "Preprandial",
            2 => "Postprandial",
            3 => "Fasting",
            4 => "Casual",
            5 => "Bedtime",
            _ => "unknown"
        };

        // update measurements with meal context
        if (Measurements.ContainsKey(seqNo))
        {
            var (timestamp, value, hasCtx, ctx) = Measurements[seqNo];
            Measurements[seqNo] = (timestamp, value, true, mealCtx);
        }
        else
        {
            // add meal context if received before measurement data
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

    
    // TODO: 
    private static void GlucoseMeasurementCharacteristic_ValueChanged(GattCharacteristic sender,
        GattValueChangedEventArgs args)
    {
        CryptographicBuffer.CopyToByteArray(args.CharacteristicValue, out var data);
        //            Console.WriteLine("GlucoseMeasurementCharacteristic - Value changed: " + GetGlucoseMeasurement(data));
        var (seqNo, timestamp, glucose, recordIncludesContextInformation) = ReadMeasurement(data);
        if (Measurements.ContainsKey(seqNo))
        {
            // update if measurement meal context is received and stored before measurement
            var (oldtimestamp, oldvalue, hasCtx, ctx) = Measurements[seqNo];
            Measurements[seqNo] = (timestamp, glucose, true, ctx);
        }
        else
        {
            // add new measurement, without meal context
            Measurements.Add(seqNo, (timestamp, glucose, recordIncludesContextInformation, null));
        }
    }

    // TODO: explain this or remove it
    private static string GetGlucoseMeasurement(byte[] data)
    {
        var (seqNo, timestamp, glucose, recordIncludesContextInformation) = ReadMeasurement(data);

        var flags = data[0];

        var typeSample = data[14];
        var type = typeSample >>> 4;
        var sample = typeSample & 0x0F;

        return flags + " | " + seqNo + " | " + timestamp.Year + "/" + timestamp.Month + "/" + timestamp.Day + " " +
               timestamp.Hour + ":" + timestamp.Minute + ":" + timestamp.Second + " | " + glucose + " | " + typeSample +
               " | " + type + " | " + sample + " | " + recordIncludesContextInformation;
    }

    // TODO: document method; clean up
    private static (int seqNo, DateTime timestamp, float glucose, bool recordIncludesContextInformation)
        ReadMeasurement(byte[] data)
    {
        var flags = data[0];

        var timeOffsetFieldPresent = (flags & 1) == 1;
        var glucoseConcentrationAndTypeSampleLocationPresent = (flags & 2) == 2;
        var glucoseConcentrationInUnitsOfMmolPerL = (flags & 4) == 4;
        var sensorStatusAnnunciationFieldPresent = (flags & 8) == 8;
        var recordIncludesContextInformation = (flags & 16) == 16;

        var seqNo = data[1] | (data[2] << 8);
        var year = data[3] | (data[4] << 8);
        var month = data[5];
        var day = data[6];
        var hour = data[7];
        var minute = data[8];
        var second = data[9];
        var timeOffset = 0;
        if (timeOffsetFieldPresent) timeOffset = data[10] | (data[11] << 8);

        var glucoseConsentration = -1.0f;
        if (timeOffsetFieldPresent)
            glucoseConsentration = ReadMedFloat16(data[13], data[12]);
        else
            glucoseConsentration = ReadMedFloat16(data[11], data[10]);

        DateTime timestamp = new(year, month, day, hour, minute, second, DateTimeKind.Local);

        if (timeOffsetFieldPresent) timestamp.AddMinutes(timeOffset);

        return (seqNo, timestamp, glucoseConsentration, recordIncludesContextInformation);
    }

    private static float ReadMedFloat16(byte hi, byte lo)
    {
        var exp = hi >>> 7 == 1 ? -(((byte)~hi >>> 4) + 1) : hi >>> 4;
        var mantissa = lo | ((hi & 0x0F) << 8);
        var val = (float)(mantissa * Math.Pow(10, exp + 3)); // appears to use mol/L - converted to mmol/L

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

    // Todo: 
    private static string GlucoseFeatureString(byte[] data)
    {
        if (data is null || data.Length != 2) return "invalid";

        var LowBatteryDetectionDuringMeasurementSupport = (data[0] & (1 << 0)) != 0;
        var SensorMalfunctionDetectionSupport = (data[0] & (1 << 1)) != 0;
        var SensorSampleSizeSupport = (data[0] & (1 << 2)) != 0;
        var SensorStripInsertionErrorDetectionSupport = (data[0] & (1 << 3)) != 0;
        var SensorStripTypeErrorDetectionSupport = (data[0] & (1 << 4)) != 0;
        var SensorResultHighLowDetectionSupport = (data[0] & (1 << 5)) != 0;
        var SensorTemperatureHighLowDetectionSupport = (data[0] & (1 << 6)) != 0;
        var SensorReadInterruptDetectionSupport = (data[0] & (1 << 7)) != 0;
        var GeneralDeviceFaultSupport = (data[1] & (1 << 0)) != 0;
        var TimeFaultSupport = (data[1] & (1 << 1)) != 0;
        var MultipleBondSupport = (data[1] & (1 << 2)) != 0;
        var Reserved1 = (data[1] & (1 << 3)) != 0;
        var Reserved2 = (data[1] & (1 << 4)) != 0;
        var Reserved3 = (data[1] & (1 << 5)) != 0;
        var Reserved4 = (data[1] & (1 << 6)) != 0;
        var Reserved5 = (data[1] & (1 << 7)) != 0;

        return "[" + LowBatteryDetectionDuringMeasurementSupport
                   + "," + SensorMalfunctionDetectionSupport
                   + "," + SensorSampleSizeSupport
                   + "," + SensorStripInsertionErrorDetectionSupport
                   + "," + SensorStripTypeErrorDetectionSupport
                   + "," + SensorResultHighLowDetectionSupport
                   + "," + SensorTemperatureHighLowDetectionSupport
                   + "," + SensorReadInterruptDetectionSupport
                   + "," + GeneralDeviceFaultSupport
                   + "," + TimeFaultSupport
                   + "," + MultipleBondSupport
                   + "," + Reserved1
                   + "," + Reserved2
                   + "," + Reserved3
                   + "," + Reserved4
                   + "," + Reserved5
                   + "]";
    }


    private static string CreateFileName()
    {
        var currentDateTime = DateTime.Today;
        return "glucose_data_" + currentDateTime.Year + "-" + currentDateTime.Month + "-" + currentDateTime.Day +
               ".csv";
    }
}