# macOS and iOS app builds: codesign failed on the runtime packs' signed libraries

Every build of a macOS or iOS app bundle on the CI runner failed with `codesign ... timestamps differ by 182 seconds - check your system clock`
(`libclrgc.dylib` on macOS, `libmono-component-hot_reload.dylib` on iOS). The message misleads: the signing is ad-hoc with `--timestamp=none` and the
runner's clock matched Apple's servers (checked with a `-v:n` build). The failing files are ones the .NET runtime packs ship already signed by
Microsoft, and the error comes from replacing that signature. That the 182 seconds is a property of the signature itself is an inference from the
number being the same on every run.

`src/Directory.Build.targets` removes the signatures of every `.dylib` in the app bundle before `_CodesignAppBundle`, which signs each of them again.
Removing only `libclrgc.dylib` was tried first: macOS passed and the iOS build then failed on the next file, so the target does not name files.

Verified by running the Apple and CoreGraphics workflows on the branch (both passed, including the iOS simulator check).
