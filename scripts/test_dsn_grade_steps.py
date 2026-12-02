"""Synthetic numeric checks; no customer's pattern vertices or rules included."""
import importlib.util
import json
import tempfile
import unittest
from pathlib import Path

SPEC=importlib.util.spec_from_file_location("dsn_grade_steps",Path(__file__).with_name("decode-optitex-dsn-grading.py"))
MODULE=importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(MODULE)


class GradeStepChecks(unittest.TestCase):
    def test_adjacent_steps_accumulate_outward_from_base(self):
        pairs=[[3,1],[4,2],[0,0],[-5,3],[-7,4]]
        self.assertEqual(MODULE.cumulative_increments(pairs,2),[[7,3],[4,2],[0,0],[-5,3],[-12,7]])

    def test_base_need_not_be_third_slot(self):
        self.assertEqual(MODULE.cumulative_increments([[0,0],[2,5],[3,-1]],0),[[0,0],[2,5],[5,4]])
        self.assertEqual(MODULE.cumulative_increments([[2,5],[3,-1],[0,0]],2),[[5,4],[3,-1],[0,0]])

    def test_invalid_steps_are_rejected(self):
        for pairs,base in [([],0),([[0,0]],1),([[1,0]],0),([[0,float("nan")]],0),([[0,0],[1]],0)]:
            with self.assertRaises(ValueError):
                MODULE.cumulative_increments(pairs,base)

    def test_inventory_hash_must_match_source(self):
        with tempfile.TemporaryDirectory() as temporary:
            folder=Path(temporary);source=folder/"synthetic.dsn";source.write_bytes(b"synthetic")
            inventory=folder/"inspection.json";inventory.write_text(json.dumps(dict(contourRecords=[],binaryOffset=0,
                coordinateKey="0x12345678",sizes=[dict(name="BASE")],baseSizeIndex=0,sourceSha256="0"*64)),encoding="utf-8")
            with self.assertRaisesRegex(ValueError,"does not belong"):
                MODULE.decode(source,inventory,folder/"output.json")


if __name__=="__main__":
    unittest.main()
