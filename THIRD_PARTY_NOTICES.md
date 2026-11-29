# Third-party notices

## sherpa-onnx

The application includes `org.k2fsa.sherpa.onnx` and its `win-x64` runtime package version `2.0.3`. Both NuGet package manifests declare Apache-2.0. The x64 published application includes the managed binding and `sherpa-onnx-c-api.dll`/ONNX Runtime native binaries. Upstream project and license information: [sherpa-onnx](https://github.com/k2-fsa/sherpa-onnx). Preserve its license and required notices when redistributing.

## Wake-word model files

JX does not include or redistribute model weights. Users supply the five expected model files and must review the exact publisher terms before use or onward distribution. The on-screen acknowledgment is not a license grant. See [WAKE_WORDS.md](docs/WAKE_WORDS.md).

## Release review

This notice identifies the newly added native inference dependency only; it is not a complete software bill of materials or legal determination for all transitive components. Before signing or redistribution, inventory every shipped binary, include each applicable license/notice, and verify the model terms.