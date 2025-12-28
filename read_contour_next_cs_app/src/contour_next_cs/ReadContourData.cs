using System.Runtime.InteropServices;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Devices.Enumeration;
using Windows.Graphics.Printing;
using Windows.Security.Cryptography;
using Windows.Storage.Streams;

namespace read_contour_next_cs_app.contour_next_cs;

// TODO: document Bluetooth specification references
// TODO: declare BT specification IDs as const

public static class ReadContourData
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
        
        // Key: System.DeviceInterface.Bluetooth.VendorId, Value: 359
        // Key: System.DeviceInterface.Bluetooth.VendorIdSource, Value: 1
        
        // Vendor ID source: https://learn.microsoft.com/en-us/windows/win32/properties/props-system-deviceinterface-bluetooth-vendoridsource
        // 0x01 => Bluetooth SIG assigned vendor ID
        // Vendor IDs found in https://www.bluetooth.com/specifications/assigned-numbers/ (chapter 7 - Company Identifiers)

        // Contour Next device is vendor ID 359 = 0x0167, Ascensia Diabetes Care US Inc. 
        
        // TODO: only include necessary properties
        string[] requestedProperties =
        [
            
            "System.DeviceInterface.Bluetooth.DeviceAddress",
            "System.DeviceInterface.Bluetooth.Flags",
            "System.DeviceInterface.Bluetooth.LastConnectedTime",
            "System.DeviceInterface.Bluetooth.Manufacturer",
            "System.DeviceInterface.Bluetooth.ModelNumber",
            "System.DeviceInterface.Bluetooth.ProductId",
            "System.DeviceInterface.Bluetooth.ProductVersion",
            "System.DeviceInterface.Bluetooth.ServiceGuid",
            "System.DeviceInterface.Bluetooth.VendorId",
            "System.DeviceInterface.Bluetooth.VendorIdSource",
            "System.Devices.Aep.Bluetooth.Cod.Major",
            "System.Devices.Aep.Bluetooth.Cod.Minor",
            "System.Devices.Aep.DeviceAddress",
            "System.Devices.Aep.IsConnected",
            "System.Devices.Aep.Manufacturer",
            "System.Devices.Aep.IsPresent",
            "System.Devices.Aep.IsPaired",
            "System.Devices.Aep.CanPair",
            "System.Devices.Aep.ModelId",
            "System.Devices.Aep.ModelName",
            "System.Devices.Aep.Bluetooth.Le.AddressType",
            "System.Devices.Aep.Bluetooth.Le.Appearance",
            "System.Devices.Aep.Bluetooth.Le.Appearance.Category",
            "System.Devices.Aep.Bluetooth.Le.Appearance.Subcategory",
            "System.Devices.Aep.Bluetooth.Le.IsConnectable"
        ];

        
        // Discover Bluetooth LE devices
        // https://learn.microsoft.com/en-us/windows/uwp/devices-sensors/aep-service-class-ids
        //
        // Set up Advanced Query Syntax (AQS) filter using protocol ID for Bluetooth LE
        // Bluetooth LE protocol ID: {bb7bb05e-5972-42b5-94fc-76eaa7084d49}
        
        // ReSharper disable once InconsistentNaming
        const string aqsAllBluetoothLEDevices =
            "(System.Devices.Aep.ProtocolId:=\"{bb7bb05e-5972-42b5-94fc-76eaa7084d49}\")";

        // create device watcher
        var deviceWatcher = DeviceInformation.CreateWatcher(
            aqsAllBluetoothLEDevices,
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
            var appearanceSubcategory =
                (ushort)info.Properties["System.Devices.Aep.Bluetooth.Le.Appearance.Subcategory"];
            
            // TODO: merge branches or remove check for Contour name -> make generic
            if (appearance is >= 1024 and <= 1087 || (appearanceCategory == 16 && appearanceSubcategory == 0))
            {
                deviceWatcher.Stop();
                glucoseDeviceInformation = info;
                Console.WriteLine("Found device with appearance = Glucose Meter.");
                Console.WriteLine("Name: " + info.Name + " , address: " +
                                  info.Properties["System.Devices.Aep.DeviceAddress"]);
            }
            else if (info.Name.StartsWith("Contour"))
            {
                deviceWatcher.Stop();
                glucoseDeviceInformation = info;
                Console.WriteLine("Found device with name starting with 'Contour': " + info.Name + " , address: " +
                                  info.Properties["System.Devices.Aep.DeviceAddress"]);
            }

        };

        // set up default no-op callbacks
        deviceWatcher.Updated += (sender, info) => { };

        deviceWatcher.Removed += (sender, info) => { };

        deviceWatcher.EnumerationCompleted += (sender, info) => { };

        
        // Start watcher and scan
        
        Console.WriteLine("Scanning for BLE devices for max " + ScanInterval + " seconds");

        deviceWatcher.Start();

        Task.Delay(ScanInterval * 1000).Wait();

        
        // TODO: merge with check for device not found, and print message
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
            Environment.Exit(1);
        }

        // Read values from device, write to file
        var outputFileName = CreateFileName();
        
        // TODO: handle IO exceptions 
        File.Delete(outputFileName);
        
        await ReadContourDevice(glucoseDeviceInformation, outputFileName);
        
        Console.WriteLine("Wrote data to file '" + outputFileName + "'");
    }


    // ReSharper disable once UnusedMethodReturnValue.Local
    private static async Task<GattDeviceServicesResult> ReadContourDevice(DeviceInformation info,
        string outputFileName)
    {
        
        // Get device from ID
        var bluetoothLeDevice = await BluetoothLEDevice.FromIdAsync(info.Id);

        // Check device type and category
        if (bluetoothLeDevice.BluetoothDeviceId.IsClassicDevice || bluetoothLeDevice.Appearance.Category != 16 ||
            bluetoothLeDevice.Appearance.SubCategory != 0)
        {
            Console.WriteLine("Invalid device type");
            Environment.Exit(1);
        }

        // Request access
        var deviceAccessStatus = await bluetoothLeDevice.RequestAccessAsync();

        if (deviceAccessStatus != DeviceAccessStatus.Allowed)
        {
            Console.WriteLine("Failed to access device. Status: " + deviceAccessStatus);
            Environment.Exit(1);
        }

        // Pair device
        if (bluetoothLeDevice.DeviceInformation.Pairing.IsPaired)
        {
            Console.WriteLine("Device already paired");
        }
        else
        {
            Console.WriteLine("Attempting to pair device. Turn on device. Press up arrow to activate PIN");
            Console.WriteLine("Press enter to continue.");
            Console.ReadLine();

            // TODO: optimise const declarations ; check if other pairing kinds and protection levels are supported by Contour Next
            const DevicePairingKinds ceremonySelected = DevicePairingKinds.ProvidePin;
            const DevicePairingProtectionLevel protectionLevel = DevicePairingProtectionLevel.EncryptionAndAuthentication;

            var customPairing = bluetoothLeDevice.DeviceInformation.Pairing.Custom;
            customPairing.PairingRequested += PairingRequestedHandler;

            var devicePairingResult = await customPairing.PairAsync(ceremonySelected, protectionLevel);

            if (devicePairingResult.Status != DevicePairingResultStatus.Paired)
            {
                Console.WriteLine("Failed to pair device. Status: " + devicePairingResult.Status);
                Environment.Exit(1);
            }
        }

        // Get GATT services in uncached mode
        
        var result = await bluetoothLeDevice.GetGattServicesAsync(BluetoothCacheMode.Uncached);

        if (result.Status != GattCommunicationStatus.Success)
        {
            Console.WriteLine(
                "Failed to communicate with device. Trying turning on bluetooth connection on device by pressing up arrow for 3 seconds.");
            Console.WriteLine("Status: " + result.Status);
            Environment.Exit(1);
        }

        GattCharacteristic? recordAccessControlPointCharacteristic = null;
        GattCharacteristic? glucoseMeasurementCharacteristic = null;
        GattCharacteristic? glucoseMeasurementContextCharacteristic = null;

        var foundGlucoseService = false;
        foreach (var service in result.Services)
            if (service.Uuid.ToString().Equals("00001808-0000-1000-8000-00805f9b34fb"))
            {
                Console.WriteLine("Found glucose service");
                foundGlucoseService = true;

                var serviceAccessStatus = await service.RequestAccessAsync();

                if (serviceAccessStatus != DeviceAccessStatus.Allowed)
                {
                    Console.WriteLine("Failed to access service. Status: " + serviceAccessStatus);
                    Environment.Exit(1);
                }

                var gattOpenStatus = await service.OpenAsync(GattSharingMode.SharedReadOnly);

                if (gattOpenStatus != GattOpenStatus.Success && gattOpenStatus != GattOpenStatus.AlreadyOpened)
                {
                    Console.WriteLine("Failed to open service. Status: " + gattOpenStatus);
                    Environment.Exit(1);
                }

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
                        case "00002a52-0000-1000-8000-00805f9b34fb":
                            recordAccessControlPointCharacteristic = characteristic;
                            break;
                        case "00002a18-0000-1000-8000-00805f9b34fb":
                            glucoseMeasurementCharacteristic = characteristic;
                            break;
                        case "00002a34-0000-1000-8000-00805f9b34fb":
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

        if (writeresult == GattCommunicationStatus.Success)
        {
            //                Console.WriteLine("Turned on indicate on RecordAccessControlPointCharacteristic");
        }
        else
        {
            Console.WriteLine("Bad ClientCharacteristicConfigurationDescriptor write - RecordAccessControlPointCharacteristic");
            Environment.Exit(1);
        }

        // Turn on notify on glucose measurement
        
        writeresult =
            await glucoseMeasurementCharacteristic.WriteClientCharacteristicConfigurationDescriptorAsync(
                GattClientCharacteristicConfigurationDescriptorValue.Notify);
        if (writeresult == GattCommunicationStatus.Success)
        {
            //                Console.WriteLine("Turned on notify on GlucoseMeasurementCharacteristic");
        }
        else
        {
            Console.WriteLine("Bad ClientCharacteristicConfigurationDescriptor write - GlucoseMeasurementCharacteristic");
            Environment.Exit(1);
        }

        // Turn on notify on glucose measurement context
        
        writeresult =
            await glucoseMeasurementContextCharacteristic.WriteClientCharacteristicConfigurationDescriptorAsync(
                GattClientCharacteristicConfigurationDescriptorValue.Notify);
        if (writeresult == GattCommunicationStatus.Success)
        {
            //               Console.WriteLine("Turned on notify on GlucoseMeasurementContextCharacteristic");
        }
        else
        {
            Console.WriteLine("Bad ClientCharacteristicConfigurationDescriptor write - GlucoseMeasurementContextCharacteristic");
            Environment.Exit(1);
        }

        // Add callback handlers
        
        glucoseMeasurementCharacteristic.ValueChanged += GlucoseMeasurementCharacteristic_ValueChanged;
        glucoseMeasurementContextCharacteristic.ValueChanged += GlucoseMeasurementContextCharacteristic_ValueChanged;
        recordAccessControlPointCharacteristic.ValueChanged += RecordAccessControlPointCharacteristic_ValueChanged;


        // Send (1,1) to record access control point - op code: Report Stored Records, operator: All records 
        
        byte[] send = { 1, 1 };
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

        // TODO: Check to see if turning off matters 
        
        // Turn off indicate on record access control point
        writeresult =
            await recordAccessControlPointCharacteristic.WriteClientCharacteristicConfigurationDescriptorAsync(
                GattClientCharacteristicConfigurationDescriptorValue.None);
        //if (writeresult == GattCommunicationStatus.Success)
        //{
        //    Console.WriteLine("Turned off indicate on RecordAccessControlPointCharacteristic");
        //}
        //else
        //{
        //    Console.WriteLine("Bad CCCD write - RecordAccessControlPointCharacteristic");
        //}

        
        // Turn off notify on glucose measurement
        
        writeresult =
            await glucoseMeasurementCharacteristic.WriteClientCharacteristicConfigurationDescriptorAsync(
                GattClientCharacteristicConfigurationDescriptorValue.None);
        //if (writeresult == GattCommunicationStatus.Success)
        //{
        //    Console.WriteLine("Turned off notify on GlucoseMeasurementCharacteristic");
        //}
        //else
        //{
        //    Console.WriteLine("Bad CCCD write - GlucoseMeasurementCharacteristic");
        //}

        
        // Turn off notify on glucose measurement context
        
        writeresult =
            await glucoseMeasurementContextCharacteristic.WriteClientCharacteristicConfigurationDescriptorAsync(
                GattClientCharacteristicConfigurationDescriptorValue.None);
        //if (writeresult == GattCommunicationStatus.Success)
        //{
        //    Console.WriteLine("Turned off notify on GlucoseMeasurementContextCharacteristic");
        //}
        //else
        //{
        //    Console.WriteLine("Bad CCCD write - GlucoseMeasurementContextCharacteristic");
        //}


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

        // TODO: check if result must be returned
        return result;
    }


    private static void GlucoseMeasurementContextCharacteristic_ValueChanged(GattCharacteristic sender,
        GattValueChangedEventArgs args)
    {
        CryptographicBuffer.CopyToByteArray(args.CharacteristicValue, out var data);

        var flags = data[0];
        var seqNo = data[1] | (data[2] << 8);
        var mealCtxValue = data[3]; // assumes has meal context and nothing else - good enough for now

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
            // add if received before measurement data
            Measurements.Add(seqNo, (null, null, true, mealCtx));
        }

        // Console.WriteLine("GlucoseMeasurementContextCharacteristic - Value changed: " + flags + " | " + seqNo + " | " + mealCtx);
    }

    // TODO: what does this do?
    private static void RecordAccessControlPointCharacteristic_ValueChanged(GattCharacteristic sender,
        GattValueChangedEventArgs args)
    {
        // TODO: why use CryptographicBuffer class?
        // TODO: verify sender?
        CryptographicBuffer.CopyToByteArray(args.CharacteristicValue, out var data);
        if (data[0] != 6 && data[2] != 1 && data[3] != 1)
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

    private static void PairingRequestedHandler(DeviceInformationCustomPairing sender,
        DevicePairingRequestedEventArgs args)
    {
        Console.Write("Provide PIN (6 digits): ");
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