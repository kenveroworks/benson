#import "AudioInputBridge.h"

static NSError *InputRouteError(NSString *reason) {
    return [NSError errorWithDomain:@"BensonAudioInput" code:1
                           userInfo:@{NSLocalizedDescriptionKey: reason}];
}

NSError *BensonInstallInputTap(AVAudioInputNode *input, AVAudioNodeTapBlock tap) {
    @try {
        // The hardware can change even after its format was checked. Let AVFAudio choose the format.
        [input installTapOnBus:0 bufferSize:1024 format:nil block:tap];
        return nil;
    } @catch (NSException *exception) {
        // AVFAudio can throw an Objective-C exception while a route is changing. Do not let it unwind
        // through a Swift task. The caller treats this as a failed attempt and retries after a delay.
        return InputRouteError(exception.reason ?: exception.name);
    }
}

NSError *BensonStartInputEngine(AVAudioEngine *engine) {
    @try {
        [engine prepare];
        NSError *error = nil;
        if ([engine startAndReturnError:&error]) {
            return nil;
        }
        return error ?: InputRouteError(@"The microphone engine could not start.");
    } @catch (NSException *exception) {
        return InputRouteError(exception.reason ?: exception.name);
    }
}
