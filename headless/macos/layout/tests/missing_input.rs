//! What the runner gets (through the C ABI) when an input from the helper is
//! missing or unreadable: an error with a code, never "no slots", which looks
//! like a reward screen without rewards.
//!
//! Why through the C ABI: it is what the runner calls. `layout_json` stays the
//! layout itself, which `layout.rs` compares with the recorded C# answers.
//! [Claude Sonnet 5.5, 2026-11-30]

use serde_json::{Value, json};
use std::ffi::{CStr, CString};
use wfinfo_layout::{wfinfo_layout, wfinfo_layout_free};

fn answer(helper: Value) -> Value {
    let input = json!({"helper": helper, "rewardWidth": 968, "rewardHeight": 235,
        "rewardY": 316, "lineHeight": 48});
    let input = CString::new(input.to_string()).expect("no NUL");
    // SAFETY: `input` is a valid NUL-terminated string; the answer is freed once.
    let text = unsafe {
        let p = wfinfo_layout(input.as_ptr());
        assert!(!p.is_null());
        let s = CStr::from_ptr(p).to_str().expect("UTF-8").to_string();
        wfinfo_layout_free(p);
        s
    };
    serde_json::from_str(&text).expect("JSON out")
}

fn screen(width: Value, height: Value, lines: Value) -> Value {
    json!({"width": width, "height": height, "uiScaleMin": 1, "uiScaleMax": 1, "lines": lines})
}

fn expect_code(helper: Value, code: &str, message: &str) {
    let out = answer(helper.clone());
    assert_eq!(out["error"]["code"], code, "{helper} gave {out}");
    assert_eq!(out["error"]["message"], message, "{helper}");
}

#[test]
fn an_unreadable_image_size_is_lay_003() {
    for (width, height) in [
        (json!(null), json!(1080)),
        (json!("1920"), json!(1080)),
        (json!(1920), json!(0)),
        (json!(-5), json!(1080)),
    ] {
        expect_code(
            screen(width, height, json!([])),
            "LAY-003",
            "the helper answer has no readable image size (width and height must be numbers above 0)",
        );
    }
}

#[test]
fn a_line_list_that_is_not_a_list_is_lay_004() {
    for lines in [json!(null), json!("text"), json!({}), json!(7)] {
        expect_code(
            screen(json!(1920), json!(1080), lines),
            "LAY-004",
            "the helper answer's lines value is not a list",
        );
    }
}

#[test]
fn lines_that_are_all_unreadable_are_lay_005() {
    let broken = json!([
        7,
        {"box": {"x": 1, "y": 2, "width": 3, "height": 4}},
        {"text": "Forma Blueprint"},
        {"text": "Forma Blueprint", "box": {"x": 1, "y": 2, "width": 3}},
        {"text": "Forma Blueprint", "box": {"x": "1", "y": 2, "width": 3, "height": 4}},
    ]);
    expect_code(
        screen(json!(1920), json!(1080), broken),
        "LAY-005",
        "none of the 5 text lines in the helper answer can be read (each needs text and a box)",
    );
}

#[test]
fn a_helper_error_without_lines_is_lay_006() {
    let mut helper = screen(json!(1920), json!(1080), json!([]));
    helper["error"] = json!("no display");
    expect_code(
        helper,
        "LAY-006",
        "the helper reported an error and sent no text lines: no display",
    );
}

#[test]
fn a_screen_without_rewards_stays_an_answer_without_slots() {
    // No text at all; a blank helper error; text that is readable but useless
    // (blank text, no height) next to nothing else.
    let blank = json!([{"text": " ", "box": {"x": 1, "y": 2, "width": 3, "height": 4}},
        {"text": "Forma Blueprint", "box": {"x": 1, "y": 2, "width": 3, "height": 0}}]);
    let mut blank_error = screen(json!(1920), json!(1080), json!([]));
    blank_error["error"] = json!("  ");
    let mut null_error = screen(json!(1920), json!(1080), json!([]));
    null_error["error"] = json!(null);
    for helper in [
        screen(json!(1920), json!(1080), json!([])),
        screen(json!(1920), json!(1080), blank),
        blank_error,
        null_error,
    ] {
        let out = answer(helper.clone());
        assert!(out.get("error").is_none(), "{helper} gave {out}");
        assert_eq!(out["slots"], json!([]), "{helper}");
    }
}

#[test]
fn one_readable_line_is_enough_to_run_the_layout() {
    let lines = json!([7, {"text": "Warframe", "box": {"x": 1, "y": 2, "width": 3, "height": 4}}]);
    let out = answer(screen(json!(1920), json!(1080), lines));
    assert!(out.get("error").is_none(), "{out}");
}

#[test]
fn a_missing_field_is_still_lay_001() {
    let out = answer(json!({"width": null, "lines": []}));
    assert_eq!(out["error"]["code"], "LAY-001", "{out}");
}
