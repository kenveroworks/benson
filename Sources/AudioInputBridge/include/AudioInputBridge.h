#import <AVFoundation/AVFoundation.h>

NS_ASSUME_NONNULL_BEGIN

/// Returns an error when the microphone route cannot accept a tap.
NSError * _Nullable BensonInstallInputTap(AVAudioInputNode *input, AVAudioNodeTapBlock tap);

/// Returns an error when the microphone engine cannot start.
NSError * _Nullable BensonStartInputEngine(AVAudioEngine *engine);

NS_ASSUME_NONNULL_END
