# Graphify と CodeGraph の効率比較調査

- 調査日：2026年12月25日／調査対象HEAD：`fed37fd4`
- 履歴の対象：AgentsView の cv10 プロジェクト、2026年12月12日〜25日（調査時点までの14日間）
- Git 対象範囲：`master` のコミット日時（JST）基準で、From・To を含む24件。12月12日〜14日のコミットはなし。
  - From（期間内の先頭）：`07621b9710d761fc3f8842df8962c225226cb209`（2026年12月15日 15:21:24）
  - To（調査時点の末尾）：`fed37fd404afcbdeaf5d1ffa1e2c64d27c3027f5`（2026年12月25日 08:55:24）
  - 期間開始直前のコミットは `7aece64242074fa85b2037a2b0f1f3233770c15a`。先頭を含む履歴は `git log 7aece642..fed37fd4`、期間全体の差分は `git diff 7aece642..fed37fd4` で確認できる。
- 状態：調査のみ。既存の索引を使用し、設定変更・再構築は行っていない。

## 1. 結論

CV10 のコード調査では **CodeGraph を優先する現行方針を維持する**。今回の3件では検索時間の中央値が Graphify の約1/27〜1/69 で、行番号付きのソースも取得できた。`BuildSelectCodeWhere` の定義は、実ファイルにある4件すべてを CodeGraph が返し、Graphify は2件を返した。

一方、同名のメソッドや関連ファイルが多い検索では、CodeGraph の出力が大きくなる。対象の型やファイルが分かっている場合は検索語に加え、必要に応じて `maxFiles` でソースを取得するファイル数を絞る。

## 2. 検索時間と出力量

検索時間の計測は調査時点の HEAD でのみ行った。Windows 上の同じ CV10 作業フォルダで、Graphify CLI（`graphify query`）と常駐型 CodeGraph MCP（`codegraph_explore`）に同じ検索語を渡した。各3回の所要時間の中央値を比較し、速度比は Graphify の時間を CodeGraph の時間で割って四捨五入した。

| 検索語 | Graphify | CodeGraph | 速度比 | Graphify 出力 | CodeGraph 出力 |
|---|---:|---:|---:|---:|---:|
| `GetKubunCalcFlag` | 1,308 ms | 19 ms | 69倍 | 9,730字 | 1,594字 |
| `BuildSelectCodeWhere` | 1,310 ms | 49 ms | 27倍 | 5,193字 | 24,968字 |
| `MenuData.cs` | 1,310 ms | 24 ms | 55倍 | 15,942字 | 10,300字 |

Graphify は主にノードと関係、CodeGraph は関連するソース本文も返す。`BuildSelectCodeWhere` では CodeGraph が7ファイルの関連情報を返し、出力は Graphify の約4.8倍になった。文字数は出力量の目安であり、追加のファイル読込みを含むセッション全体のトークン削減率は未計測。

## 3. 定義の検出と索引の状態

`BuildSelectCodeWhere` の検索結果を `rg` で確認した定義と照合した。呼出箇所は件数に含めていない。

| 定義（ファイル名と行番号） | Graphify | CodeGraph |
|---|---|---|
| `BaseMenteViewModel.cs:253` | 検出 | 検出 |
| `MasterShohinMenteViewModel.cs:118` | 検出 | 検出 |
| `MasterYosanHanbaiMenteViewModel.cs:46` | 未検出 | 検出 |
| `MasterYosanBrandMenteViewModel.cs:46` | 未検出 | 検出 |

| 調査時点の状態 | Graphify | CodeGraph |
|---|---|---|
| 索引ファイル | `graphify-out/graph.json` | `.codegraph/codegraph.db` |
| ファイル更新日 | 2026年12月17日 | 2026年12月25日 |
| ファイルサイズ | 約43.6 MB | 約99.3 MB |
| 行番号 | あり | あり |
| ソース本文 | なし | あり |

Graphify は毎回 CLI を起動し、CodeGraph は常駐 MCP を利用した。索引の更新日も異なるため、速度比には起動方式の差が含まれる。予算系2件の未検出の原因や、ほかの検索語での検出率はこの結果だけでは判断できない。

## 4. AgentsView の利用履歴

対象期間の通常集計（自動実行・単発セッションを除外）では、ツール呼出しは合計2,197回。専用ツール名 `mcp__codegraph__codegraph_explore` で記録されたのは2セッション3回で、Codex の `exec` 内からの呼出しも別途確認した。集計の重複や記録形式の違いがあるため、利用総数は確定していない。

- 12月21日：[CodeGraph の導入確認と共通規約の変更](http://127.0.0.1:8080/sessions/codex/01a296ba-26b4-7462-ad13-8d52ca85a690)（発言27〜39）。初回は索引を認識できず、ユーザーによる初期化後に同じ検索でソース・呼出元・関連テストを取得できた。共通の `AGENTS.md` に CodeGraph 優先の手順を追加し、リポジトリの Graphify 設定も同日に削除された（`d591bd85`）。
- 12月24日：[メニューの調査](http://127.0.0.1:8080/sessions/codex/01a2a739-a53c-7ee2-b8e9-a8eed0fe667f)（発言34〜40）。`MenuData.cs` を含む CodeGraph 呼出しを確認した。
- Graphify は設定や文書からの記述削除が検索にヒットした。ツール入力を対象にした今回の検索では `graphify query` の実行履歴を確認できなかった。利用がなかったとは断定できない。

## 5. 用途別の推奨

| 用途 | 推奨する手段 |
|---|---|
| C# の定義・呼出元・影響範囲の調査 | CodeGraph を優先 |
| 広範囲の構造・依存関係の可視化 | 必要時に Graphify を検討 |
| 文字列・SQL・設定・XAML の確認、索引で検索できない箇所 | `rg` と実ファイル |
| 過去の判断・作業経緯の確認 | AgentsView |

今回の結果からは、Graphify を日常のコード検索手順に戻す必要性は低い。可視化の使いやすさ、索引の構築・更新コスト、作業全体の所要時間は比較対象に含めていない。
