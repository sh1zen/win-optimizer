# Language resources

`en.json` owns the resource keys and composite-format contract. Each supported
language must contain the same unique keys, nonempty text and unchanged format
arguments such as `{0}` and `{1:N0}`. Preserve filesystem expressions and product
names when translating; review confirmations and destructive-action descriptions
for their full meaning.

Add new text to every language file in the same change. Keep UTF-8 characters
literal and use typographic quotes inside values. Do not copy English prose into
another language to satisfy key coverage.

## Language selection and search

Use the culture code as the JSON file name. Set `_Meta_LanguageDisplayName`
to the label for the language picker. If the label is blank or missing, the
picker uses the culture's native name or, if unavailable, the file name without
the extension.

Before the shell applies a saved preference, `LocalizationService` checks the
UI culture, its parent, the two-letter language code and finally English.
At startup, `App` selects the saved language or English if no preference exists.
For a missing or empty string, the service tries English and then displays `[key]`.

The title-bar search indexes translations from all installed catalogues.
Keep related search terms together. A query cannot combine words from
different translations or from a title and its description.

## Validation

Run the Localization filter in the [test guide](../../../../../tests/README.md#domain-filters).

These checks verify key references and enum-derived security labels in English.
They check key parity, values and composite-format arguments for language
resources. Validate visual layout through the native UI hosts
when a translation changes control sizing or text direction.
