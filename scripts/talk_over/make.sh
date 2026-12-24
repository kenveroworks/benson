#!/bin/zsh
# Makes the talk-over detector from nothing: scenes from made-up voices in made-up rooms, then the training.
#
#     scripts/talk_over/make.sh <empty folder, 8 GB> [out.json]
#
# Without out.json it only makes the scenes. Afterwards write the shared scores anew, which the tests on every platform
# compare with: BENSON_WRITE_SCORES=1 swift test --filter TalkOverTests/testScoresAreTheSharedOnes
set -euo pipefail
here=${0:A:h}
root=${here:h:h}
work=${1:?a folder to work in}
mkdir -p $work/build
audio=$root/Sources/Jarvis/Audio
tests=$root/Tests/JarvisTests
# The app finds the weights through its word lists; the scene maker needs neither.
print 'import Foundation
enum VoiceLexicon { static func sharedResourceDirectories() -> [URL] { [] } }' > $work/build/Nothing.swift
cp $here/scenes.swift $work/build/main.swift
swiftc -O -swift-version 5 -D TALK_OVER_SCENES -o $work/scenes $work/build/main.swift $work/build/Nothing.swift \
    $audio/{EchoDelayFinder,EchoPathFilter,TalkOverListener,TalkOverDetector}.swift $tests/{TalkOverRooms,TalkOverSpeech}.swift
[[ -n ${ONLY_BUILD:-} ]] && exit
$work/scenes $work/sentences 0 7200
$work/scenes $work/words 20000 3000 short
$work/scenes $work/held-out 90000 600
[[ -n ${2:-} ]] && python3 $here/train.py $2 $work/held-out $work/sentences $work/words
