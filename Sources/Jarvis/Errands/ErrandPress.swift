import Foundation

/// What a press on a control, or Return in a field, does on the page. Its forms and fields say so, and not the words on a button.
struct ErrandPress: Decodable, Equatable, Sendable {
    /// The button that Return presses.
    var label = ""
    /// What stands in the fields that it sends.
    var text = ""
    var sends = false
    var isSearch = false
    /// The search is a form with more than one field.
    var isOfSeveral = false
    /// The address that the form goes to. Empty: the page's own, or none is told.
    var to = ""
    /// The form posts, or only a script reads it, and the press does more than look something up.
    var posts = false
    /// Tells one form that posts from another. Empty: the page does not say.
    var form = ""
    /// What stands in other forms of the page while a plain button is pressed. A script could send that too.
    var others = ""
    /// What the task had typed and what goes out with this search, by control.
    var searched: [String] = []

    private enum CodingKeys: String, CodingKey {
        case label, text, sends, to, posts, form, others, searched
        case isSearch = "search", isOfSeveral = "several"
    }
}
