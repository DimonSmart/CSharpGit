cask "csharpgit" do
  arch arm: "arm64", intel: "x64"

  version "0.1.57"

  sha256 arm: "aa442f1df49c55f9ccba85967c3a0216272fe268e75cf79193c0a127dabf8d83",
         intel: "3b91cfeb10464020815d7cccb6ae176dc3dde93f93c538d28ad20e1f9e99206d"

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

