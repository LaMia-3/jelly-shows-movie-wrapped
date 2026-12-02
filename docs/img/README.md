Placeholders for the README screenshots. Add these files, then uncomment the image lines in README.md:

tab.png        home page with the Year in Review tab, report showing
totals.png     top of the report: hours, movies vs shows, comparison to last year
tops.png       top movies and top shows with posters
charts.png     day-of-week and time-of-day charts
highlights.png first watch, longest binge, longest day
admin.png      dashboard settings page
mobile.png     the tab on a phone

PNG or JPG, around 1400px wide for desktop shots and 500px for the phone shot.

catalog.png is different: it is the tile Jellyfin shows for the plugin in its catalog, published through
`imageUrl` in manifest.json. It is rendered from catalog.svg, so edit the SVG and re-render rather than
editing pixels:

    docker run --rm --cap-add=SYS_ADMIN --user root -v "$PWD:/src" zenika/alpine-chrome:124 \
      --no-sandbox --disable-gpu --window-size=1000,560 \
      --screenshot=/src/docs/img/catalog.png file:///src/docs/img/catalog.svg
    docker run --rm -v "$PWD:/src" -w /src alpine:latest sh -c \
      'apk add --no-cache pngquant >/dev/null && pngquant --quality=70-95 --speed 1 --force --output docs/img/catalog.png docs/img/catalog.png'

The raw URL of this file is what every server fetches, so renaming it means editing manifest.json.
