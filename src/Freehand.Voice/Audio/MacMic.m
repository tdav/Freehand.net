#import <AVFoundation/AVFoundation.h>

typedef void (*DeviceCallback)(void *, const char *, const char *);
typedef void (*AccessCallback)(void *, int);
typedef void (*SamplesCallback)(void *, const float *, int);

void FreehandMicDevices(void *context, DeviceCallback emit) {
    @autoreleasepool {
        AVCaptureDevice *preferred = [AVCaptureDevice defaultDeviceWithMediaType:AVMediaTypeAudio];
        if (preferred) emit(context, preferred.uniqueID.UTF8String, preferred.localizedName.UTF8String);

        AVCaptureDeviceDiscoverySession *discovery = [AVCaptureDeviceDiscoverySession
            discoverySessionWithDeviceTypes:@[AVCaptureDeviceTypeMicrophone, AVCaptureDeviceTypeExternal]
            mediaType:AVMediaTypeAudio position:AVCaptureDevicePositionUnspecified];
        for (AVCaptureDevice *device in discovery.devices) {
            if (![device.uniqueID isEqualToString:preferred.uniqueID])
                emit(context, device.uniqueID.UTF8String, device.localizedName.UTF8String);
        }
    }
}

void FreehandMicRequestAccess(void *context, AccessCallback done) {
    @autoreleasepool {
        AVAuthorizationStatus status = [AVCaptureDevice authorizationStatusForMediaType:AVMediaTypeAudio];
        if (status != AVAuthorizationStatusNotDetermined) {
            done(context, status == AVAuthorizationStatusAuthorized);
            return;
        }
        // macOS завершает приложение при запросе без описания в Info.plist.
        if (![NSBundle.mainBundle objectForInfoDictionaryKey:@"NSMicrophoneUsageDescription"]) {
            done(context, -1);
            return;
        }
        [AVCaptureDevice requestAccessForMediaType:AVMediaTypeAudio
            completionHandler:^(BOOL granted) { done(context, granted); }];
    }
}

@interface FreehandMicRecorder : NSObject <AVCaptureAudioDataOutputSampleBufferDelegate>
@property(nonatomic, strong) AVCaptureSession *session;
@property(nonatomic, strong) dispatch_queue_t queue;
@property(nonatomic, strong) AVCaptureAudioDataOutput *output;
@property(nonatomic) SamplesCallback samples;
@property(nonatomic) void *context;
@end

@implementation FreehandMicRecorder
- (void)captureOutput:(AVCaptureOutput *)output didOutputSampleBuffer:(CMSampleBufferRef)buffer
       fromConnection:(AVCaptureConnection *)connection {
    CMBlockBufferRef data = CMSampleBufferGetDataBuffer(buffer);
    if (!data) return;
    size_t size = CMBlockBufferGetDataLength(data);
    if (!size || size % sizeof(float) != 0 || size > INT_MAX) return;
    char *bytes = NULL;
    size_t contiguous = 0;
    if (CMBlockBufferGetDataPointer(data, 0, &contiguous, NULL, &bytes) == noErr && contiguous == size) {
        self.samples(self.context, (float *)bytes, (int)(size / sizeof(float)));
    } else {
        NSMutableData *copy = [NSMutableData dataWithLength:size];
        if (CMBlockBufferCopyDataBytes(data, 0, size, copy.mutableBytes) == noErr)
            self.samples(self.context, copy.bytes, (int)(size / sizeof(float)));
    }
}

- (void)stop {
    [self.session stopRunning];
    [self.output setSampleBufferDelegate:nil queue:NULL];
    // Дождаться последнего вызова перед освобождением управляемого контекста.
    dispatch_sync(self.queue, ^{});
}
@end

void *FreehandMicStart(const char *uid, void *context, SamplesCallback samples) {
    @autoreleasepool {
        if ([AVCaptureDevice authorizationStatusForMediaType:AVMediaTypeAudio] != AVAuthorizationStatusAuthorized)
            return NULL;
        AVCaptureDevice *device = [AVCaptureDevice deviceWithUniqueID:@(uid)];
        if (!device || ![device hasMediaType:AVMediaTypeAudio]) return NULL;
        AVCaptureDeviceInput *input = [AVCaptureDeviceInput deviceInputWithDevice:device error:NULL];
        FreehandMicRecorder *recorder = [FreehandMicRecorder new];
        recorder.session = [AVCaptureSession new];
        if (!input || ![recorder.session canAddInput:input]) return NULL;
        [recorder.session addInput:input];
        recorder.output = [AVCaptureAudioDataOutput new];
        if (![recorder.session canAddOutput:recorder.output]) return NULL;
        recorder.output.audioSettings = @{
            AVFormatIDKey:@(kAudioFormatLinearPCM), AVSampleRateKey:@16000,
            AVNumberOfChannelsKey:@1, AVLinearPCMBitDepthKey:@32, AVLinearPCMIsFloatKey:@YES,
            AVLinearPCMIsBigEndianKey:@NO, AVLinearPCMIsNonInterleaved:@NO
        };
        recorder.context = context;
        recorder.samples = samples;
        recorder.queue = dispatch_queue_create("net.freehand.mic", DISPATCH_QUEUE_SERIAL);
        [recorder.output setSampleBufferDelegate:recorder queue:recorder.queue];
        [recorder.session addOutput:recorder.output];
        [recorder.session startRunning];
        if (!recorder.session.running) {
            [recorder stop];
            return NULL;
        }
        return (__bridge_retained void *)recorder;
    }
}

void FreehandMicStop(void *handle) {
    @autoreleasepool {
        FreehandMicRecorder *recorder = (__bridge_transfer FreehandMicRecorder *)handle;
        [recorder stop];
    }
}
