cask "csharpgit" do
  arch arm: "arm64", intel: "x64"

  version "0.1.58"

  sha256 arm: "fdbd548bdbb669e31de6e274042d21b985c5728a5849551858bb18e293793615",
         intel: "a0a81feeda60d870dc93c66a0bb1bb2a31e5c2d5270f2ad030515b85f3e8ebbc"

  url "https://github.com/DimonSmart/CSharpGit/releases/download/v#{version}/CSharpGit-v#{version}-osx-#{arch}-app.zip"

  name "CSharpGit"
  desc "Cross-platform Git client built with C#, .NET and Uno Platform"
  homepage "https://github.com/DimonSmart/CSharpGit"

  app "CSharpGit.app"

  caveats <<~EOS
    CSharpGit is currently unsigned and not notarized.
    On first launch macOS may require using Open from the Finder context menu.
  EOS
end

