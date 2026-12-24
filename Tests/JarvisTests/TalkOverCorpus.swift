import Foundation

/// What Benson says and what people say over it, for the talk-over tests. The "tune" half was looked at while the
/// feature was built; the "held" half was run at the end.
enum TalkOverCorpus {
    enum Half: String, CaseIterable { case tune, held }

    /// Replies from one word to a minute of speech, on purpose with words in them that would mean something if a person
    /// said them ("stop", "open", "Benson", "no").
    static func replies(_ half: Half) -> [String] { half == .tune ? tuneReplies : heldReplies }

    private static let tuneReplies: [String] = [
        "Done.",
        "It's on.",
        "Opened Figma.",
        "It's a quarter past nine.",
        "Your timer is set for ten minutes.",
        "I closed the other tabs and kept this one.",
        "There are two files with that name. Which one do you want?",
        "The train stops at Central, and the next stop after that is the harbour.",
        "You can stop the recording from the menu bar at any time.",
        "To open it, click the second button. Then scroll down and pick export.",
        "No, that page has no price on it. The shop only shows it once you sign in.",
        "Benson can do that, but it needs the Accessibility permission first. Open System Settings, then Privacy.",
        "I found three flights tomorrow morning. The cheapest leaves at six fifteen and costs ninety euros. The other two leave after eight. Do you want me to open the first one?",
        "The article says that sleep matters more than people think. Most adults need between seven and nine hours. Going to bed at the same time every day helps more than sleeping in at the weekend.",
        "Here's what the error means. The program tried to read a file that isn't there. Check the name of the folder first, because the capital letters matter. If that looks right, run the install step again and the file should come back.",
        "Your first meeting is at nine with the design team. At eleven you have a call with the bank. The afternoon is free until four, when the weekly review starts. You also asked me to remind you to water the plants before you leave.",
        "Go to the shop page, find the blue jacket and add it to the basket. Then wait for the discount to show up, because it can take a moment. If it doesn't, close the page and open it again. Tell me when you are ready to pay.",
        "The short answer is yes. The longer answer is that it depends on how you use it. If you mostly write and read, the small one is fine. If you edit video, get the one with more memory. The battery is the same in both, and so is the screen. The big one is heavier, though, and it costs four hundred more. I would try them both in a shop before you decide."
    ]

    private static let heldReplies: [String] = [
        "Okay.",
        "Muted.",
        "Saved to your desktop.",
        "It's twelve degrees and cloudy.",
        "I sent the message to your sister.",
        "The song is paused. Say play to carry on.",
        "I couldn't find that file. Do you remember when you last had it open?",
        "Wait for the green light, then press the button once. It stops by itself.",
        "The meeting was cancelled this morning, and nobody has picked a new time.",
        "You have four new emails. One is from the school, and it asks for a reply by Friday.",
        "Search for the street name instead. The map does not know the building, but it knows the road.",
        "Benson keeps that on this computer. Nothing is sent anywhere until you ask for something that needs it.",
        "The recipe needs flour, two eggs, some butter and a little salt. Mix them, then leave the dough for an hour. Bake it for twenty minutes. Shall I write a shopping list?",
        "That word has two meanings. One is a small boat with a flat bottom. The other is a person who tries to win by guessing. In this sentence the author means the boat.",
        "Your computer is slow because the disk is almost full. The largest folder is Downloads, with sixty gigabytes. Most of that is old installers. You can delete those without losing anything. Do you want to see the list before I move them to the bin?",
        "The match finished two all. The home side scored first, from a corner, and then sat back for most of the second half. The visitors turned it around in five minutes. Then, right at the end, a penalty made it level again. They play the return match on Tuesday.",
        "Read the first paragraph again, slowly. The writer never says that the plan worked. She says that people believed it had worked, which is a different thing. Look at the last line too. She asks who paid for it, and she leaves that open. That is the point of the whole piece.",
        "There are three ways to do this. The first is to copy the table by hand, which is fine if it is short. The second is to export it and open the file in Numbers. The third is to ask me to do it every Monday, and then you never have to think about it. If the page changes its layout, the third way can break. In that case I will tell you, and we can set it up again together."
    ]

    /// Said to Benson while it talks: stops, its name, corrections, new requests.
    static func interruptions(_ half: Half) -> [String] { half == .tune ? tuneInterruptions : heldInterruptions }

    private static let tuneInterruptions: [String] = [
        "stop", "stop talking", "Benson, stop", "Benson", "Benson, what time is it", "wait, the other one",
        "no, the second one", "actually, open the blue one", "open YouTube", "scroll down", "play some music",
        "close this tab", "can you read the last part again", "search for a hotel in Rome", "never mind",
        "cancel that", "what about tomorrow", "send it to my brother instead", "that's enough", "be quiet"
    ]

    private static let heldInterruptions: [String] = [
        "stop it", "okay stop", "please stop", "Benson, be quiet", "hey Benson", "Benson, open my calendar", "no, not that one",
        "wait, go back", "actually, make it five", "I meant the red one", "turn the volume down", "switch to Safari",
        "pause the music", "could you make it shorter", "show me the first one", "write that down for me", "set a timer for six minutes",
        "how much does it cost", "shut up", "that's wrong"
    ]

    /// People talking to each other near the computer, not to Benson.
    static func bystanders(_ half: Half) -> [String] { half == .tune ? tuneBystanders : heldBystanders }

    private static let tuneBystanders: [String] = [
        "I think we should leave around six", "did you see the game last night", "she said the meeting moved to Friday",
        "we're going to be late again", "how are you doing today", "he was really annoyed about it",
        "yeah, that's what I told him too", "and then the dog ran off with it", "do you want some coffee",
        "it was so cold in there yesterday", "my mum is coming on Sunday", "I don't know, maybe next year"
    ]

    private static let heldBystanders: [String] = [
        "the kids are at my sister's place", "I've never been there in the summer", "are you hungry yet",
        "they changed the whole kitchen", "honestly, I would just ignore it", "he's been like that since March",
        "that's so funny, I had the same thing", "we never went back after that", "what did you say to her",
        "I'll pick them up on the way home", "she's got a new job in the city", "yes, exactly, that's my point"
    ]
}
