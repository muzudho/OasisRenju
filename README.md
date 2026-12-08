# OasisRenju

Game Oasis 向けの連珠 GUI です。C# と MonoGame で、ローカル PC 上の対局と棋譜レビューを作ります。

## 初版の目標

- 15路盤で思考エンジン同士が一局対戦し、終局後に棋譜をたどれるようにする。
- 黒の禁手と勝敗を判定する。基本ルールと珠型を選ぶ手順を分け、最初の珠型にはタラグチ10を予定する。 [国際連珠ルール](https://www.renju.net/rifrules/) · [タラグチ10の開始手順](https://www.renju.net/starting/)
- 結果、棋譜、珠型、エンジンの名前と版を保存し、ワラベンチャーの対局記事に使えるようにする。

思考エンジンは [KifuwarabeRenjuSilicone](https://github.com/muzudho/KifuwarabeRenjuSilicone) で開発します。現在はプロジェクトの立ち上げ段階です。
