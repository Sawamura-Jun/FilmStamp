# FilmStamp

![FilmStamp preview showing a Velvia stamp in the upper-left corner of a Falcon 9 photo](docs/filmstamp.jpg)

*Photo / 写真 — [SpaceX](https://www.flickr.com/photos/spacexphotos/16511594820/)*

## English

A WPF app for Windows 11. Choose one of the four corners of a JPEG and stamp the film simulation name into it.

### Usage

1. Drop JPEGs onto the window or open them with **Open photos**. Multiple files can be added at once.
2. Select one photo from the list below, then choose a **Film simulation** and **Position**. The defaults are Velvia and the bottom right. The name must be selected manually.
3. Adjust **Text size**, **Margin**, and **Opacity** with the sliders and check the **Corner preview**. Use **Stamp on / off** to compare with the original. Changed values are kept when you switch photos. **Reset defaults** or restarting the app restores all three to their defaults.
4. Press **Overwrite photo** to overwrite the selected file directly. No backup or differently named file is left behind.
5. **Clear all** empties the list and preview. It does not change the original files or the stamp settings.

List the available names, one per line in UTF-8, in **FilmStamp.ini** in the same folder as the executable. Changes take effect the next time the app starts.

### How saving works

- Uses Georgia Italic and chooses ivory or charcoal based on the brightness beneath the text. The defaults are a text size of 1.5% of the shorter side (0.5–5.0%), a margin of 2.0% of the shorter side (0.5–8.0%), and 65% opacity (1–100%). Increase the text size if it would be less than 4 pixels.
- Margin is the distance from the edge of the image to the outline of the glyphs themselves. The same pixel count is used horizontally and vertically, and the faint shadow is not included. The **Corner preview** also shows the margin to the selected corner.
- It checks the EXIF UserComment and the Windows XPComment. If either already contains a name from the settings file, overwriting is cancelled. If there is other text, the name is appended on a new line.
- Only the JPEG blocks (MCUs) touched by the text and its shadow are recompressed. The original quantization tables and sampling are reused, and the DCT coefficients elsewhere are preserved. Redoing the entropy coding may change the file size.
- A temporary file is written in the same folder, then the image size, comments, and all DCT coefficients are checked against the original, along with a check that the original has not changed, before it replaces the original. Embedded thumbnails are not updated.
- If there is not enough room in the EXIF to append, free space of the form verified with real FUJIFILM X-T6 photos is reused. The data arrangement after the embedded thumbnail and the references to the capture information are examined, and saving is allowed only when it can be written safely.
- Typical 8-bit color or grayscale JPEGs are supported. If a file cannot be processed — for example, one containing multiple images (MPF), insufficient free EXIF space, or a corrupt file — it is not overwritten.

### Development

Open `FilmStamp/FilmStamp.slnx` in Visual Studio 2026 on Windows, or use the .NET 10 SDK.

```powershell
dotnet build .\FilmStamp\FilmStamp.slnx -c Release
dotnet test .\FilmStamp\FilmStamp.slnx -c Release
```

Additional tests that use real JPEGs require setting the `FILMSTAMP_TEST_COPIES` environment variable to the path of a folder containing unprocessed JPGs. The tests write only to temporary copies. JPEG processing uses BitMiracle.LibJpeg.NET. Include the Licenses folder when distributing.

---

## 日本語

Windows 11 用の WPF アプリです。JPEG の四隅から1か所を選び、フィルムシミュレーション名を焼き込みます。

### 使い方

1. JPEG をウィンドウにドロップするか、**Open photos** で開きます。複数ファイルをまとめて追加できます。
2. 下の一覧から1枚を選び、**Film simulation** と **Position** を指定します。初期値は Velvia と右下です。名称は手動で選びます。
3. **Text size**（文字サイズ）、**Margin**（余白）、**Opacity**（不透明度）のスライダーで調整し、**Corner preview** で確認します。**Stamp on / off** で元画像と比較できます。変更した値は写真を切り替えても維持されます。**Reset defaults** またはアプリの再起動で3項目が初期値に戻ります。
4. **Overwrite photo** を押すと選択中のファイルを直接上書きします。バックアップや別名のファイルは残りません。
5. **Clear all** で一覧とプレビューを空にします。元のファイルやスタンプの設定は変更されません。

名称の候補は実行ファイルと同じフォルダーの **FilmStamp.ini** に UTF-8 で1行ずつ記載します。変更は次回起動時に反映されます。

### 保存の仕組み

- Georgia Italic を使用し、文字の下の明るさからアイボリーかチャコールを選びます。文字サイズは短辺の1.5%（0.5～5.0%）、余白は短辺の2.0%（0.5～8.0%）、不透明度は65%（1～100%）が初期値です。文字サイズが4ピクセル未満になる場合は大きくしてください。
- 余白は画像の端から文字本体の輪郭までの距離です。縦横とも同じピクセル数を使い、薄い影は含めません。Corner preview には選択した隅までの余白も表示します。
- Exif の UserComment と Windows 用の XPComment を調べ、どちらかに設定ファイル内の名称があれば上書きを中止します。別のメモがある場合は改行して名称を追記します。
- 文字と影がかかる JPEG ブロック群（MCU）だけを再圧縮します。元の量子化テーブルとサンプリングを使用し、ほかの領域の DCT 係数を維持します。可逆符号化のやり直しでファイルサイズが変わることがあります。
- 同じフォルダーに一時ファイルを書き込み、画像サイズ、コメント、全 DCT 係数の照合と原本の変更チェックを行ってから置き換えます。埋め込みサムネイルは更新しません。
- Exif に追記する容量が足りない場合、FUJIFILM X-T6 の実写で確認した形式の空き領域を再利用します。埋め込みサムネイルの後ろにあるデータの並びと撮影情報の参照先を調べ、安全に書き込めるときだけ保存します。
- 8ビットの一般的なカラーまたはグレースケール JPEG が対象です。複数画像を含む MPF、Exif の空き容量不足、破損ファイルなど、処理できない場合は上書きしません。

### 開発

Windows 上の Visual Studio 2026 で `FilmStamp/FilmStamp.slnx` を開くか、.NET 10 SDK を使います。

```powershell
dotnet build .\FilmStamp\FilmStamp.slnx -c Release
dotnet test .\FilmStamp\FilmStamp.slnx -c Release
```

実写 JPEG を使う追加テストでは、環境変数 FILMSTAMP_TEST_COPIES に未処理の JPG を含むフォルダーのパスを指定します。テストは一時コピーにのみ書き込みます。JPEG 処理には BitMiracle.LibJpeg.NET を使用しています。配布時は Licenses フォルダーを含めてください。
